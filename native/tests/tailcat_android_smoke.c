// Load the packaged Android Go bridge in an isolated shell process. No user data.
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <arpa/inet.h>
#include <unistd.h>
typedef char *(*call_t)(const char *);
typedef void (*free_t)(char *);
int main(int argc, char **argv) {
    if (argc!=3) return 2;
    setenv("TS_DEBUG_ALWAYS_USE_DERP","true",1);
    void *lib=dlopen(argv[1],RTLD_NOW);
    if (!lib) { puts("Cannot load Android Tailcat library"); return 3; }
    call_t call=(call_t)dlsym(lib,"rh_tailcat_call"); free_t release=(free_t)dlsym(lib,"rh_tailcat_free");
    if (!call || !release) return 4;
    if (!strcmp(argv[2],"--start-only")) {
        char *created=call("{\"op\":\"create\"}");
        char *hp=strstr(created,"\"handle\":"); if (!hp) { release(created); return 12; }
        int h=atoi(hp+9); release(created); char req[128];
        snprintf(req,sizeof(req),"{\"op\":\"start\",\"handle\":%d,\"target\":\"127.0.0.1:8740\"}",h);
        char *started=call(req); int failed=strstr(started,"\"error\"")!=NULL;
        puts(failed ? "Application UID startup failed" : "Application UID startup passed"); release(started);
        snprintf(req,sizeof(req),"{\"op\":\"close\",\"handle\":%d}",h); char *closed=call(req); release(closed);
        return failed ? 13 : 0;
    }
    FILE *f=fopen(argv[2],"rb"); if (!f) return 5;
    char input[4096]={0},address[2049]={0}; fread(input,1,sizeof(input)-1,f); fclose(f);
    char *p=strstr(input,"\"address\":\""); if (!p) return 6; p+=11;
    char *end=strchr(p,'"'); if (!end || end-p>=sizeof(address)) return 7;
    memcpy(address,p,(size_t)(end-p));
    char *result=call("{\"op\":\"create\"}"); p=strstr(result,"\"handle\":");
    if (!p) { release(result); return 8; } int handle=atoi(p+9); release(result);
    snprintf(input,sizeof(input),"{\"op\":\"dial\",\"handle\":%d,\"address\":\"%s\"}",handle,address);
    result=call(input); p=strstr(result,"\"port\":");
    if (!p) { puts("Android relay dial failed"); release(result); return 9; }
    int port=atoi(p+7); release(result);
    int fd=socket(AF_INET,SOCK_STREAM,0); struct sockaddr_in remote={.sin_family=AF_INET,.sin_port=htons((unsigned short)port)};
    inet_pton(AF_INET,"127.0.0.1",&remote.sin_addr);
    if (connect(fd,(struct sockaddr *)&remote,sizeof(remote))) return 10;
    struct timeval timeout={.tv_sec=30}; setsockopt(fd,SOL_SOCKET,SO_RCVTIMEO,&timeout,sizeof(timeout));
    const char *request="GET /proof HTTP/1.1\r\nHost: phone-proof\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    write(fd,request,strlen(request));
    char response[4096]={0}; int used=0,n;
    while (used<sizeof(response)-1 && (n=read(fd,response+used,sizeof(response)-1-used))>0) used+=n;
    close(fd);
    snprintf(input,sizeof(input),"{\"op\":\"close\",\"handle\":%d}",handle); result=call(input); release(result);
    if (!strstr(response,"retrohub-tailcat-phone-proof")) { puts("Phone proof response failed"); return 11; }
    puts("Android ARM64 to Windows Tailcat relay-only proof passed."); return 0;
}
