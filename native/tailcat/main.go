// RetroHub's narrow C ABI for Tailcat. No shell, VPN, or arbitrary port forwarding.
package main

/*
#include <stdlib.h>
#ifdef __ANDROID__
#include <android/log.h>
static void rh_tailcat_log(const char *s) { __android_log_write(ANDROID_LOG_ERROR, "RetroHubTailcat", s); }
#else
static void rh_tailcat_log(const char *s) { (void)s; }
#endif
#cgo android LDFLAGS: -llog
*/
import "C"

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"runtime"
	"strconv"
	"sync"
	"time"
	"unsafe"

	"github.com/tailscale/tailcat"
	"tailscale.com/net/netmon"
)

const syncPort = 8740

type identity struct {
	Key *tailcat.PrivateKey `json:"key"`
}
type request struct {
	Op         string `json:"op"`
	Handle     int    `json:"handle"`
	State      string `json:"state"`
	Target     string `json:"target"`
	Address    string `json:"address"`
	Interfaces string `json:"interfaces"`
}

// Android app UIDs cannot enumerate interfaces through netlink. Supply the
// platform interface snapshot from .NET, as Tailscale's Android app does via Java.
var interfaceState struct {
	sync.RWMutex
	values []netmon.Interface
	once   sync.Once
}

func configureInterfaces(snapshot string) error {
	if runtime.GOOS != "android" || snapshot == "" {
		return nil
	}
	var entries []struct {
		Name      string   `json:"name"`
		Index     int      `json:"index"`
		Loopback  bool     `json:"loopback"`
		Addresses []string `json:"addresses"`
	}
	if err := json.Unmarshal([]byte(snapshot), &entries); err != nil {
		return errors.New("cannot read Android network interfaces")
	}
	var values []netmon.Interface
	for _, entry := range entries {
		flags := net.FlagUp | net.FlagRunning
		if entry.Loopback {
			flags |= net.FlagLoopback
		}
		item := netmon.Interface{Interface: &net.Interface{Name: entry.Name, Index: entry.Index, MTU: 1500, Flags: flags}, AltAddrs: []net.Addr{}}
		for _, address := range entry.Addresses {
			_, network, err := net.ParseCIDR(address)
			if err == nil {
				ip, _, _ := net.ParseCIDR(address)
				network.IP = ip
				item.AltAddrs = append(item.AltAddrs, network)
			}
		}
		if len(item.AltAddrs) > 0 {
			values = append(values, item)
		}
	}
	if len(values) == 0 {
		return errors.New("Android has no usable network connection")
	}
	interfaceState.Lock()
	interfaceState.values = values
	interfaceState.Unlock()
	interfaceState.once.Do(func() {
		netmon.RegisterInterfaceGetter(func() ([]netmon.Interface, error) {
			interfaceState.RLock()
			defer interfaceState.RUnlock()
			return append([]netmon.Interface(nil), interfaceState.values...), nil
		})
	})
	return nil
}

type response struct {
	Error   string `json:"error,omitempty"`
	Handle  int    `json:"handle,omitempty"`
	State   string `json:"state,omitempty"`
	Address string `json:"address,omitempty"`
	Port    int    `json:"port,omitempty"`
}
type bridge struct {
	mu      sync.Mutex
	id      identity
	server  *tailcat.Server
	clients map[string]*tailcat.Client
	closers map[net.Conn]bool
	closed  bool
}

var registry = struct {
	sync.Mutex
	next  int
	items map[int]*bridge
}{items: map[int]*bridge{}}

func quiet(string, ...any) {}

func (b *bridge) track(c net.Conn) bool {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.closed {
		c.Close()
		return false
	}
	b.closers[c] = true
	return true
}
func (b *bridge) proxy(a, c net.Conn) {
	if !b.track(a) {
		c.Close()
		return
	}
	if !b.track(c) {
		a.Close()
		return
	}
	defer func() {
		a.Close()
		c.Close()
		b.mu.Lock()
		delete(b.closers, a)
		delete(b.closers, c)
		b.mu.Unlock()
	}()
	tailcat.ProxyConns(a, c)
}
func invoke(r request) (response, error) {
	if err := configureInterfaces(r.Interfaces); err != nil {
		return response{}, err
	}
	if r.Op == "create" {
		id := identity{Key: tailcat.NewPrivateKey()}
		id.Key.Public.RegionID = -1
		if r.State != "" {
			if err := json.Unmarshal([]byte(r.State), &id); err != nil || id.Key == nil || id.Key.Private.IsZero() || id.Key.Public.PresharedKey.IsZero() {
				return response{}, errors.New("invalid saved Tailcat identity")
			}
		}
		b := &bridge{id: id, clients: map[string]*tailcat.Client{}, closers: map[net.Conn]bool{}}
		registry.Lock()
		registry.next++
		h := registry.next
		registry.items[h] = b
		registry.Unlock()
		state, _ := json.Marshal(id)
		return response{Handle: h, State: string(state)}, nil
	}
	registry.Lock()
	b := registry.items[r.Handle]
	registry.Unlock()
	if b == nil {
		return response{}, errors.New("Tailcat is not running")
	}
	switch r.Op {
	case "start":
		host, port, err := net.SplitHostPort(r.Target)
		if err != nil || net.ParseIP(host) == nil {
			return response{}, errors.New("invalid local sync endpoint")
		}
		if n, _ := strconv.Atoi(port); n < 1 || n > 65535 {
			return response{}, errors.New("invalid local sync port")
		}
		b.mu.Lock()
		if b.closed {
			b.mu.Unlock()
			return response{}, net.ErrClosed
		}
		if b.server != nil {
			b.mu.Unlock()
			return response{}, errors.New("Tailcat listener already started")
		}
		s := &tailcat.Server{Key: b.id.Key.Private, PresharedKey: b.id.Key.Public.PresharedKey, RegionID: b.id.Key.Public.RegionID, Logf: quiet}
		s.OnTCP = func(port uint16) func(net.Conn) {
			if port != syncPort {
				return nil
			}
			return func(remote net.Conn) {
				local, err := net.DialTimeout("tcp", r.Target, 5*time.Second)
				if err != nil {
					remote.Close()
					return
				}
				b.proxy(remote, local)
			}
		}
		b.server = s
		b.mu.Unlock()
		ctx, cancel := context.WithTimeout(context.Background(), 25*time.Second)
		defer cancel()
		if err := s.StartContext(ctx); err != nil {
			s.Close()
			b.mu.Lock()
			b.server = nil
			b.mu.Unlock()
			return response{}, errors.New("Tailcat relay connection failed; check internet access")
		}
		address := s.TailcatAddr()
		ci, err := tailcat.ParseAddr(address)
		if err != nil {
			return response{}, err
		}
		b.id.Key.Public = ci
		state, _ := json.Marshal(b.id)
		return response{Address: string(address), State: string(state)}, nil
	case "dial":
		if len(r.Address) > 2048 {
			return response{}, errors.New("invalid Tailcat address")
		}
		if _, err := tailcat.ParseAddr(tailcat.Addr(r.Address)); err != nil {
			return response{}, errors.New("invalid Tailcat address")
		}
		b.mu.Lock()
		if b.closed {
			b.mu.Unlock()
			return response{}, net.ErrClosed
		}
		client := b.clients[r.Address]
		// Each client stack needs a distinct node key. Reusing the listener's
		// key steals its DERP session and breaks reverse sync through relays.
		if client == nil {
			client = &tailcat.Client{Server: tailcat.Addr(r.Address), Logf: quiet}
			b.clients[r.Address] = client
		}
		b.mu.Unlock()
		ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
		remote, err := client.DialTCPPort(ctx, syncPort)
		cancel()
		if err != nil {
			// A restarted listener can leave an old WireGuard/netstack session
			// cached here. Recreate it once rather than staying offline forever.
			b.mu.Lock()
			if b.closed {
				b.mu.Unlock()
				return response{}, net.ErrClosed
			}
			old := client
			if b.clients[r.Address] == old {
				client = &tailcat.Client{Server: tailcat.Addr(r.Address), Logf: quiet}
				b.clients[r.Address] = client
			} else {
				client = b.clients[r.Address]
			}
			b.mu.Unlock()
			old.Close()
			retry, stop := context.WithTimeout(context.Background(), 15*time.Second)
			remote, err = client.DialTCPPort(retry, syncPort)
			stop()
		}
		if err != nil {
			return response{}, errors.New("paired device is offline or its internet connection is unavailable")
		}
		// One-shot loopback bridge: never publishes a LAN listener or arbitrary service.
		ln, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
		if err != nil {
			remote.Close()
			return response{}, err
		}
		ln.SetDeadline(time.Now().Add(5 * time.Second))
		go func() {
			defer ln.Close()
			local, err := ln.Accept()
			if err != nil {
				remote.Close()
				return
			}
			b.proxy(local, remote)
		}()
		return response{Port: ln.Addr().(*net.TCPAddr).Port}, nil
	case "close":
		registry.Lock()
		delete(registry.items, r.Handle)
		registry.Unlock()
		b.mu.Lock()
		b.closed = true
		s := b.server
		clients := b.clients
		for c := range b.closers {
			c.Close()
		}
		b.mu.Unlock()
		for _, c := range clients {
			c.Close()
		}
		if s != nil {
			s.Close()
		}
		return response{}, nil
	default:
		return response{}, fmt.Errorf("unknown bridge operation")
	}
}

//export rh_tailcat_call
func rh_tailcat_call(input *C.char) (output *C.char) {
	// Keep private keys and addresses out of error messages and native logs.
	defer func() {
		if p := recover(); p != nil {
			// Function names only: no panic values, arguments, keys, or addresses.
			pcs := make([]uintptr, 16)
			frames := runtime.CallersFrames(pcs[:runtime.Callers(3, pcs)])
			diagnostic := fmt.Sprintf("bridge panic (%T)", p)
			for {
				frame, more := frames.Next()
				diagnostic += fmt.Sprintf("\n%s:%d", frame.Function, frame.Line)
				if !more {
					break
				}
			}
			message := C.CString(diagnostic)
			C.rh_tailcat_log(message)
			C.free(unsafe.Pointer(message))
			output = C.CString(`{"error":"Tailcat operation failed"}`)
		}
	}()
	var r request
	if err := json.Unmarshal([]byte(C.GoString(input)), &r); err != nil {
		return C.CString(`{"error":"invalid bridge request"}`)
	}
	result, err := invoke(r)
	if err != nil {
		result = response{Error: err.Error()}
	}
	data, _ := json.Marshal(result)
	return C.CString(string(data))
}

//export rh_tailcat_free
func rh_tailcat_free(p *C.char) { C.free(unsafe.Pointer(p)) }
func main()                     {}
