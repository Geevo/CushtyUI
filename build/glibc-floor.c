// Binds the maths functions glibc has given new versions since 2.34 to their first versions, so a NativeAOT app
// built on a new Linux runs on any with glibc 2.34 or later (Ubuntu 22.04, Debian 12, RHEL 9, Fedora 35 and on).
//
// A program asks for the version of each function that the build machine's glibc has as its default: built on glibc
// 2.44, acosf asks for GLIBC_2.43 and cosh for GLIBC_2.44, and the program won't start on anything older. Each
// function here is reached through the linker's --wrap (CushtyUI.App.targets): calls to acosf go to __wrap_acosf, which
// calls the version of acosf every glibc has. The new versions differ from the first ones only in how errors set errno
// (glibc dropped SVID's matherr), not in the values they return.
//
// 2.34 itself is the floor because the program's start-up and threads (__libc_start_main, pthread_create) moved into
// libc there, which can't be taken back by a wrapper. CushtyGlibcCheck in CushtyUI.App.targets fails the build when a
// glibc later than this file knows of brings in a version past the floor, naming the functions to add here.
//
// Not here, on purpose: fromfp and the other C23 rounding functions, whose 2.43 versions return a different type,
// and cfgetispeed and the other terminal speed functions, whose 2.42 versions take a different kind of value.

#if defined(__x86_64__)
#define CUSHTY_FIRST "GLIBC_2.2.5"
#elif defined(__aarch64__)
#define CUSHTY_FIRST "GLIBC_2.17"
#else
#error "glibc-floor.c knows the first glibc versions on x86-64 and arm64 only"
#endif

#define CUSHTY_FIRST_OF(name) __asm__(".symver cushtyui_first_" #name "," #name "@" CUSHTY_FIRST)

#define WRAP1(type, name) \
    type cushtyui_first_##name(type); \
    CUSHTY_FIRST_OF(name); \
    type __wrap_##name(type x) { return cushtyui_first_##name(x); }

#define WRAP2(type, name) \
    type cushtyui_first_##name(type, type); \
    CUSHTY_FIRST_OF(name); \
    type __wrap_##name(type x, type y) { return cushtyui_first_##name(x, y); }

#define WRAP_INT_FIRST(type, name) \
    type cushtyui_first_##name(int, type); \
    CUSHTY_FIRST_OF(name); \
    type __wrap_##name(int n, type x) { return cushtyui_first_##name(n, x); }

// 2.44
WRAP1(double, cosh)
WRAP1(double, sinh)

// 2.43
WRAP1(float, acosf)
WRAP1(float, acoshf)
WRAP1(float, asinf)
WRAP2(float, atan2f)
WRAP1(float, atanhf)
WRAP1(float, coshf)
WRAP1(float, j0f)
WRAP1(float, j1f)
WRAP_INT_FIRST(float, jnf)
WRAP1(float, lgammaf)
WRAP1(float, log10f)
WRAP2(float, remainderf)
WRAP2(double, remainder)
WRAP1(float, sinhf)
WRAP1(float, sqrtf)
WRAP1(float, tgammaf)
WRAP1(float, y0f)
WRAP1(float, y1f)
WRAP_INT_FIRST(float, ynf)

float cushtyui_first_lgammaf_r(float, int *);
CUSHTY_FIRST_OF(lgammaf_r);
float __wrap_lgammaf_r(float x, int *sign) { return cushtyui_first_lgammaf_r(x, sign); }

// 2.39
WRAP1(double, exp10)

// 2.38
WRAP2(double, fmod)
WRAP2(float, fmodf)

// 2.35
WRAP2(double, hypot)
WRAP2(float, hypotf)
