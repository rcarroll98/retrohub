/* Non-unwinding jump for QEMU's generated code in the embedded Windows DLL.
 * The UCRT longjmp rejects a NULL Frame in a CFG-enabled host, while using
 * a non-NULL Frame attempts to unwind JIT frames with no SEH metadata.
 * Restore the MinGW x64 _JUMP_BUFFER saved by _setjmp(env, NULL) directly.
 * This is private to this DLL; it does not change the host's CRT or policy.
 */
.text
.globl rh_xemu_longjmp
.def rh_xemu_longjmp; .scl 2; .type 32; .endef
.seh_proc rh_xemu_longjmp
rh_xemu_longjmp:
    .seh_endprologue
    movl %edx, %eax
    testl %eax, %eax
    jne 1f
    movl $1, %eax
1:
    movq 8(%rcx), %rbx
    movq 24(%rcx), %rbp
    movq 32(%rcx), %rsi
    movq 40(%rcx), %rdi
    movq 48(%rcx), %r12
    movq 56(%rcx), %r13
    movq 64(%rcx), %r14
    movq 72(%rcx), %r15
    ldmxcsr 88(%rcx)
    fldcw 92(%rcx)
    movdqu 96(%rcx), %xmm6
    movdqu 112(%rcx), %xmm7
    movdqu 128(%rcx), %xmm8
    movdqu 144(%rcx), %xmm9
    movdqu 160(%rcx), %xmm10
    movdqu 176(%rcx), %xmm11
    movdqu 192(%rcx), %xmm12
    movdqu 208(%rcx), %xmm13
    movdqu 224(%rcx), %xmm14
    movdqu 240(%rcx), %xmm15
    movq 16(%rcx), %rsp
    jmp *80(%rcx)
.seh_endproc

/* Bind only this DLL's dllimport references, before the CRT import archive. */
.section .rdata,"dr"
.p2align 3
.globl __imp_longjmp
__imp_longjmp:
    .quad rh_xemu_longjmp
