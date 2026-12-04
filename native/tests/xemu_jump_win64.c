#include <windows.h>
#include <setjmp.h>
#include <stddef.h>
#include <stdio.h>
#include <string.h>

/* Guard the assembly's ABI against toolchain header changes. */
_Static_assert(offsetof(_JUMP_BUFFER, Rbx) == 8, "Rbx offset");
_Static_assert(offsetof(_JUMP_BUFFER, Rsp) == 16, "Rsp offset");
_Static_assert(offsetof(_JUMP_BUFFER, Rip) == 80, "Rip offset");
_Static_assert(offsetof(_JUMP_BUFFER, MxCsr) == 88, "MxCsr offset");
_Static_assert(offsetof(_JUMP_BUFFER, FpCsr) == 92, "FpCsr offset");
_Static_assert(offsetof(_JUMP_BUFFER, Xmm6) == 96, "Xmm6 offset");
_Static_assert(offsetof(_JUMP_BUFFER, Xmm15) == 240, "Xmm15 offset");

static jmp_buf env;
static int jump_value;

static void leave_generated_code(void)
{
    longjmp(env, jump_value);
}

int main(void)
{
    /* A generated call frame with no SEH metadata, like a TCG helper call. */
    unsigned char code[] = {
        0x48, 0x83, 0xec, 0x28, 0x48, 0xb8,
        0, 0, 0, 0, 0, 0, 0, 0,
        0xff, 0xd0, 0x48, 0x83, 0xc4, 0x28, 0xc3
    };
    void (*callback)(void) = leave_generated_code;
    const int values[] = { 0, 1, 42, -2, -3 };
    DWORD old;
    void *jit = VirtualAlloc(NULL, sizeof(code), MEM_COMMIT | MEM_RESERVE,
                            PAGE_READWRITE);
    if (!jit) {
        return 2;
    }
    memcpy(code + 6, &callback, sizeof(callback));
    memcpy(jit, code, sizeof(code));
    if (!VirtualProtect(jit, sizeof(code), PAGE_EXECUTE_READ, &old)) {
        return 3;
    }
    FlushInstructionCache(GetCurrentProcess(), jit, sizeof(code));
    for (volatile unsigned i = 0; i < sizeof(values) / sizeof(values[0]); i++) {
        jump_value = values[i];
        int result = _setjmp(env, NULL);
        if (!result) {
            ((void (*)(void))jit)();
            return 4;
        }
        if (result != (values[i] ? values[i] : 1)) {
            return 5;
        }
    }
    VirtualFree(jit, 0, MEM_RELEASE);
    puts("Generated-code jumps passed (zero, positive and negative values).");
    return 0;
}
