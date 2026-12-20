#ifndef _CRT_SECURE_NO_WARNINGS
#define _CRT_SECURE_NO_WARNINGS
#endif
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE

#include <windows.h>
#include <commdlg.h>
#include <shellapi.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <wchar.h>
#include <wctype.h>

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "comdlg32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "advapi32.lib")

#define TIMER_POLL_ID        1
#define TIMER_AUTOCLOSE_ID   2
#define TIMER_INIT_ID        3

#define IDC_REPORT_EDIT      101
#define IDC_BTN_COPY         102
#define IDC_BTN_OPEN_LOGS    103
#define IDC_BTN_RETRY_SAFE   104
#define IDC_BTN_REPORT_NOW   105
#define IDC_BTN_CLOSE        106

#define MAX_HISTORY_LINES    6
#define MAX_LINE_LEN         256
#define REPORT_BUF_CHARS     65536
#define STALL_TIMEOUT_MS     30000
#define HEADLESS_TIMEOUT_MS  60000
#define AUTOCLOSE_DELAY_MS   1200

/* Tactical dark palette matching Urbex-T */
#define CLR_BG               RGB(0x0F, 0x14, 0x12)
#define CLR_PANEL            RGB(0x16, 0x1C, 0x19)
#define CLR_BORDER           RGB(0x2A, 0x35, 0x30)
#define CLR_TEXT_PRIMARY     RGB(0xE6, 0xEB, 0xE8)
#define CLR_TEXT_SECONDARY   RGB(0x98, 0xA4, 0x9E)
#define CLR_ACCENT_GREEN     RGB(0x5B, 0x9D, 0x72)
#define CLR_ACCENT_AMBER     RGB(0xD3, 0x92, 0x39)
#define CLR_ACCENT_RED       RGB(0xD9, 0x53, 0x4F)
#define CLR_BTN_BG           RGB(0x1D, 0x25, 0x22)
#define CLR_BTN_PRIMARY      RGB(0x21, 0x3A, 0x2C)

typedef enum MonitorState {
    STATE_LAUNCHING = 0,
    STATE_SUCCESS   = 1,
    STATE_STALLED   = 2,
    STATE_FAILED    = 3
} MonitorState;

typedef struct LaunchContext {
    int headless;
    int targetIsSelfCheck;
    int softwareRenderTried;
    int currentUseSoftwareRender;
    int autoRetryAttempted;
    int allowAutoRetry;
    int stalledAlertShown;
    int childRunning;
    int attemptNumber;
    int exitCodeValid;
    DWORD exitCode;
    ULONGLONG startTick;
    ULONGLONG lastStageTick;
    ULONGLONG totalElapsedMs;

    int lastStep;
    wchar_t lastCode[64];
    wchar_t lastDesc[MAX_LINE_LEN];
    int hasErrorLine;
    wchar_t errorSource[128];
    wchar_t errorType[128];
    wchar_t errorMsg[MAX_LINE_LEN];

    wchar_t history[MAX_HISTORY_LINES][MAX_LINE_LEN];
    int historyCount;

    int hasEmbeddedOverlay;
    int extractPercent;
    uint64_t overlayOffset;
    uint64_t overlaySize;
    uint64_t overlayFnv1a;
    wchar_t selfExe[MAX_PATH * 2];
    wchar_t extractStatus[256];

    wchar_t targetExe[MAX_PATH * 2];
    wchar_t targetDir[MAX_PATH * 2];
    wchar_t extraArgs[2048];
    wchar_t logDir[MAX_PATH * 2];
    wchar_t stageFile[MAX_PATH * 2];
    wchar_t hostTraceFile[MAX_PATH * 2];
    wchar_t stdioFile[MAX_PATH * 2];
    wchar_t crashLogFile[MAX_PATH * 2];
    wchar_t startupLogFile[MAX_PATH * 2];
    wchar_t reportFile[MAX_PATH * 2];
    wchar_t attempt1Note[512];

    HANDLE childProcess;
    DWORD childPid;
    MonitorState state;
    wchar_t statusHeadline[256];
    wchar_t *reportText;
    size_t reportCap;

    /* UI handles */
    HWND hwnd;
    HWND editReport;
    HWND btnCopy;
    HWND btnOpenLogs;
    HWND btnRetrySafe;
    HWND btnReportNow;
    HWND btnClose;
    HFONT fontTitle;
    HFONT fontBody;
    HFONT fontBold;
    HFONT fontMono;
    HBRUSH brushBg;
    HBRUSH brushPanel;
    int dpi;
    int reportExpanded;
    int copyFeedbackTicks;
} LaunchContext;

static LaunchContext g_ctx;
static void EnterDiagnosticView(const wchar_t *reason);

typedef HRESULT (WINAPI *DwmSetWindowAttributeFn)(HWND, DWORD, LPCVOID, DWORD);

static int S(int px) {
    int d = g_ctx.dpi > 0 ? g_ctx.dpi : 96;
    return MulDiv(px, d, 96);
}

static void SafeCopyW(wchar_t *dst, size_t dstCap, const wchar_t *src) {
    if (!dst || dstCap == 0) return;
    if (!src) {
        dst[0] = L'\0';
        return;
    }
    wcsncpy(dst, src, dstCap - 1);
    dst[dstCap - 1] = L'\0';
}

static void AppendW(wchar_t *buf, size_t cap, size_t *pos, const wchar_t *text) {
    if (!buf || !pos || !text || *pos + 1 >= cap) return;
    size_t len = wcslen(text);
    size_t avail = cap - *pos - 1;
    if (len > avail) len = avail;
    if (len > 0) {
        wmemcpy(buf + *pos, text, len);
        *pos += len;
        buf[*pos] = L'\0';
    }
}

static void AppendFormatW(wchar_t *buf, size_t cap, size_t *pos, const wchar_t *fmt, ...) {
    if (!buf || !pos || *pos + 1 >= cap) return;
    va_list args;
    va_start(args, fmt);
    int n = _vsnwprintf(buf + *pos, cap - *pos - 1, fmt, args);
    va_end(args);
    if (n > 0) {
        *pos += (size_t)n;
        if (*pos >= cap) *pos = cap - 1;
        buf[*pos] = L'\0';
    }
}

static int ContainsInsensitiveW(const wchar_t *haystack, const wchar_t *needle) {
    if (!haystack || !needle || !needle[0]) return 0;
    size_t nlen = wcslen(needle);
    for (const wchar_t *p = haystack; *p; ++p) {
        size_t i = 0;
        while (i < nlen && p[i] && towlower(p[i]) == towlower(needle[i])) {
            ++i;
        }
        if (i == nlen) return 1;
    }
    return 0;
}

static void ApplyDarkTitleBar(HWND hwnd) {
    HMODULE dwm = LoadLibraryW(L"dwmapi.dll");
    if (!dwm) return;
    DwmSetWindowAttributeFn fn = (DwmSetWindowAttributeFn)GetProcAddress(dwm, "DwmSetWindowAttribute");
    if (fn) {
        BOOL dark = TRUE;
        fn(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, &dark, sizeof(dark));
    }
    FreeLibrary(dwm);
}

static const wchar_t *FileNameFromPath(const wchar_t *path) {
    const wchar_t *slash = wcsrchr(path, L'\\');
    const wchar_t *fslash = wcsrchr(path, L'/');
    const wchar_t *best = slash;
    if (fslash && (!best || fslash > best)) best = fslash;
    return best ? (best + 1) : path;
}

static void DirFromPath(const wchar_t *path, wchar_t *outDir, size_t cap) {
    SafeCopyW(outDir, cap, path);
    wchar_t *slash = wcsrchr(outDir, L'\\');
    wchar_t *fslash = wcsrchr(outDir, L'/');
    wchar_t *best = slash;
    if (fslash && (!best || fslash > best)) best = fslash;
    if (best) {
        *best = L'\0';
    } else {
        SafeCopyW(outDir, cap, L".");
    }
}

static void EnsureLogDirectory(void) {
    wchar_t localApp[MAX_PATH * 2];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", localApp, MAX_PATH * 2);
    if (n > 0 && n < MAX_PATH * 2 - 32) {
        _snwprintf(g_ctx.logDir, MAX_PATH * 2 - 1, L"%s\\UrbexT", localApp);
    } else {
        wchar_t tempDir[MAX_PATH * 2];
        DWORD tn = GetTempPathW(MAX_PATH * 2, tempDir);
        if (tn > 0) {
            while (tn > 0 && (tempDir[tn - 1] == L'\\' || tempDir[tn - 1] == L'/')) {
                tempDir[--tn] = L'\0';
            }
            _snwprintf(g_ctx.logDir, MAX_PATH * 2 - 1, L"%s\\UrbexT", tempDir);
        } else {
            SafeCopyW(g_ctx.logDir, MAX_PATH * 2, L".\\UrbexT-Logs");
        }
    }
    CreateDirectoryW(g_ctx.logDir, NULL);

    _snwprintf(g_ctx.stageFile, MAX_PATH * 2 - 1, L"%s\\launch-state.txt", g_ctx.logDir);
    _snwprintf(g_ctx.hostTraceFile, MAX_PATH * 2 - 1, L"%s\\host_trace.log", g_ctx.logDir);
    _snwprintf(g_ctx.stdioFile, MAX_PATH * 2 - 1, L"%s\\child_stdio.log", g_ctx.logDir);
    _snwprintf(g_ctx.crashLogFile, MAX_PATH * 2 - 1, L"%s\\crash.log", g_ctx.logDir);
    _snwprintf(g_ctx.startupLogFile, MAX_PATH * 2 - 1, L"%s\\startup.log", g_ctx.logDir);
    _snwprintf(g_ctx.reportFile, MAX_PATH * 2 - 1, L"%s\\diagnostic-report.txt", g_ctx.logDir);
}

static char *ReadFileBytesShared(const wchar_t *path, size_t maxBytes, size_t *outLen, ULONGLONG *outTotalSize) {
    if (outLen) *outLen = 0;
    if (outTotalSize) *outTotalSize = 0;

    HANDLE h = CreateFileW(
        path,
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        NULL,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (h == INVALID_HANDLE_VALUE) return NULL;

    LARGE_INTEGER sz;
    if (!GetFileSizeEx(h, &sz) || sz.QuadPart <= 0) {
        CloseHandle(h);
        return NULL;
    }
    if (outTotalSize) *outTotalSize = (ULONGLONG)sz.QuadPart;

    size_t readLen = (size_t)((ULONGLONG)sz.QuadPart > (ULONGLONG)maxBytes ? maxBytes : (size_t)sz.QuadPart);
    if ((ULONGLONG)sz.QuadPart > (ULONGLONG)maxBytes) {
        LARGE_INTEGER pos;
        pos.QuadPart = sz.QuadPart - (LONGLONG)readLen;
        SetFilePointerEx(h, pos, NULL, FILE_BEGIN);
    }

    char *buf = (char *)malloc(readLen + 1);
    if (!buf) {
        CloseHandle(h);
        return NULL;
    }

    DWORD got = 0;
    if (!ReadFile(h, buf, (DWORD)readLen, &got, NULL)) {
        free(buf);
        CloseHandle(h);
        return NULL;
    }
    CloseHandle(h);
    buf[got] = '\0';
    if (outLen) *outLen = got;
    return buf;
}

static wchar_t *Utf8ToWideAlloc(const char *utf8, size_t len) {
    if (!utf8 || len == 0) {
        wchar_t *empty = (wchar_t *)calloc(1, sizeof(wchar_t));
        return empty;
    }
    int need = MultiByteToWideChar(CP_UTF8, 0, utf8, (int)len, NULL, 0);
    if (need <= 0) {
        need = MultiByteToWideChar(CP_ACP, 0, utf8, (int)len, NULL, 0);
        if (need <= 0) return NULL;
        wchar_t *w = (wchar_t *)malloc(((size_t)need + 1) * sizeof(wchar_t));
        if (!w) return NULL;
        MultiByteToWideChar(CP_ACP, 0, utf8, (int)len, w, need);
        w[need] = L'\0';
        return w;
    }
    wchar_t *w = (wchar_t *)malloc(((size_t)need + 1) * sizeof(wchar_t));
    if (!w) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, utf8, (int)len, w, need);
    w[need] = L'\0';
    return w;
}

static void WriteUtf8File(const wchar_t *path, const wchar_t *text) {
    if (!path || !text) return;
    int wlen = (int)wcslen(text);
    int need = WideCharToMultiByte(CP_UTF8, 0, text, wlen, NULL, 0, NULL, NULL);
    if (need < 0) return;

    char *utf8 = (char *)malloc((size_t)need + 4);
    if (!utf8) return;
    /* UTF-8 BOM for Notepad compatibility on Windows */
    utf8[0] = (char)0xEF;
    utf8[1] = (char)0xBB;
    utf8[2] = (char)0xBF;
    if (need > 0) {
        WideCharToMultiByte(CP_UTF8, 0, text, wlen, utf8 + 3, need, NULL, NULL);
    }

    HANDLE h = CreateFileW(
        path,
        GENERIC_WRITE,
        FILE_SHARE_READ,
        NULL,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (h != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        WriteFile(h, utf8, (DWORD)(need + 3), &written, NULL);
        CloseHandle(h);
    }
    free(utf8);
}

static void WriteStdOutUtf8(const wchar_t *text) {
    HANDLE h = GetStdHandle(STD_OUTPUT_HANDLE);
    if (!h || h == INVALID_HANDLE_VALUE || !text) return;
    int wlen = (int)wcslen(text);
    int need = WideCharToMultiByte(CP_UTF8, 0, text, wlen, NULL, 0, NULL, NULL);
    if (need <= 0) return;
    char *utf8 = (char *)malloc((size_t)need + 1);
    if (!utf8) return;
    WideCharToMultiByte(CP_UTF8, 0, text, wlen, utf8, need, NULL, NULL);
    DWORD written = 0;
    WriteFile(h, utf8, (DWORD)need, &written, NULL);
    free(utf8);
}

static void PushHistoryLine(const wchar_t *line) {
    if (!line || !line[0]) return;
    if (g_ctx.historyCount > 0 && wcscmp(g_ctx.history[g_ctx.historyCount - 1], line) == 0) {
        return;
    }
    if (g_ctx.historyCount < MAX_HISTORY_LINES) {
        SafeCopyW(g_ctx.history[g_ctx.historyCount], MAX_LINE_LEN, line);
        g_ctx.historyCount++;
    } else {
        for (int i = 1; i < MAX_HISTORY_LINES; ++i) {
            SafeCopyW(g_ctx.history[i - 1], MAX_LINE_LEN, g_ctx.history[i]);
        }
        SafeCopyW(g_ctx.history[MAX_HISTORY_LINES - 1], MAX_LINE_LEN, line);
    }
}

static void PollStageFile(void) {
    size_t len = 0;
    char *raw = ReadFileBytesShared(g_ctx.stageFile, 65536, &len, NULL);
    if (!raw || len == 0) {
        free(raw);
        return;
    }
    wchar_t *wtext = Utf8ToWideAlloc(raw, len);
    free(raw);
    if (!wtext) return;

    int prevStep = g_ctx.lastStep;
    wchar_t prevCode[64];
    SafeCopyW(prevCode, 64, g_ctx.lastCode);

    g_ctx.historyCount = 0;

    wchar_t *p = wtext;
    while (*p) {
        wchar_t *eol = p;
        while (*eol && *eol != L'\n' && *eol != L'\r') ++eol;
        wchar_t saved = *eol;
        *eol = L'\0';

        if (wcsncmp(p, L"STAGE|", 6) == 0) {
            wchar_t *s1 = p + 6;
            wchar_t *bar1 = wcschr(s1, L'|');
            if (bar1) {
                *bar1 = L'\0';
                wchar_t *s2 = bar1 + 1;
                wchar_t *bar2 = wcschr(s2, L'|');
                if (bar2) {
                    *bar2 = L'\0';
                    wchar_t *s3 = bar2 + 1;
                    int step = _wtoi(s1);
                    if (step >= 0 && step <= 99) {
                        g_ctx.lastStep = step;
                        SafeCopyW(g_ctx.lastCode, 64, s2);
                        SafeCopyW(g_ctx.lastDesc, MAX_LINE_LEN, s3);
                        wchar_t line[MAX_LINE_LEN];
                        _snwprintf(line, MAX_LINE_LEN - 1, L"[%02d] %s", step, s3);
                        line[MAX_LINE_LEN - 1] = L'\0';
                        PushHistoryLine(line);
                    }
                }
            }
        } else if (wcsncmp(p, L"ERROR|", 6) == 0) {
            wchar_t *e1 = p + 6;
            wchar_t *bar1 = wcschr(e1, L'|');
            if (bar1) {
                *bar1 = L'\0';
                wchar_t *e2 = bar1 + 1;
                wchar_t *bar2 = wcschr(e2, L'|');
                if (bar2) {
                    *bar2 = L'\0';
                    wchar_t *e3 = bar2 + 1;
                    g_ctx.hasErrorLine = 1;
                    SafeCopyW(g_ctx.errorSource, 128, e1);
                    SafeCopyW(g_ctx.errorType, 128, e2);
                    SafeCopyW(g_ctx.errorMsg, MAX_LINE_LEN, e3);
                    wchar_t line[MAX_LINE_LEN];
                    _snwprintf(line, MAX_LINE_LEN - 1, L"[!] %s: %s", e2, e3);
                    line[MAX_LINE_LEN - 1] = L'\0';
                    PushHistoryLine(line);
                }
            }
        }

        if (saved == L'\0') break;
        p = eol + 1;
        while (*p == L'\n' || *p == L'\r') ++p;
    }

    if (g_ctx.lastStep != prevStep || wcscmp(g_ctx.lastCode, prevCode) != 0) {
        g_ctx.lastStageTick = GetTickCount64();
    }

    free(wtext);
}

static const wchar_t *DescribeExitCode(DWORD code) {
    switch (code) {
        case 0:
            return L"Код 0 — нормальное завершение (но главное окно не успело отрисоваться)";
        case 1:
            return L"Код 1 — ошибка запуска (подробности в логе ниже)";
        case 5:
            return L"Код 5 (Access Denied) — отказано в доступе при записи или запуске (проверьте антивирус/права)";
        case 112:
            return L"Код 112 (Disk Full) — недостаточно свободного места на диске";
        case 225:
            return L"Код 225 (Antivirus Block) — файл заблокирован защитником Windows или антивирусом";
        case 0xC0000005u:
            return L"0xC0000005 (Access Violation) — аварийное обращение к памяти (чаще всего нативная DLL, DirectML или видеодрайвер)";
        case 0xC0000135u:
            return L"0xC0000135 (DLL Not Found) — отсутствует системная библиотека (например VC++ Redistributable или DLL)";
        case 0xC000007Bu:
            return L"0xC000007B (Invalid Image Format) — повреждена DLL или несовместимая разрядность x86/x64";
        case 0xC0000142u:
            return L"0xC0000142 (DLL Init Failed) — ошибка инициализации системной/нативной DLL";
        case 0xC0000409u:
            return L"0xC0000409 (Stack Buffer Overrun / FailFast) — критический нативный сбой";
        case 0xC00000FDu:
            return L"0xC00000FD (Stack Overflow) — переполнение стека";
        case 0xE0434352u:
            return L"0xE0434352 (CLR Exception) — необработанное исключение .NET";
        case 0x80070005u:
            return L"0x80070005 (Access Denied) — отказано в доступе (антивирус, права папки или %TEMP%)";
        case 0x80070002u:
            return L"0x80070002 (File Not Found) — не найден обязательный файл";
        case 0x80008083u:
        case 0x80008096u:
            return L"Ошибка хоста .NET (hostfxr) — не удалось загрузить или распаковать среду выполнения .NET 8";
        case 0x80008093u:
            return L"0x80008093 — сбой распаковки/чтения single-file бандла (проверьте свободное место и антивирус)";
        case 0xC0000374u:
            return L"0xC0000374 (Heap Corruption) — повреждение кучи в нативной библиотеке";
        case 0x40010004u:
            return L"0x40010004 — процесс принудительно завершён системой или защитником";
        default:
            return L"Нестандартный код завершения процесса";
    }
}

/* ===== Embedded PE overlay payload support ===== */
#define OVERLAY_MAGIC "UBXMON01"
#define OVERLAY_CHUNK_BYTES (4 * 1024 * 1024)

static uint64_t ReadU64Le(const unsigned char *src) {
    uint64_t v = 0;
    for (int i = 0; i < 8; ++i) {
        v |= ((uint64_t)src[i]) << (i * 8);
    }
    return v;
}

static uint64_t Fnv1aUpdate(uint64_t hash, const unsigned char *buf, size_t len) {
    for (size_t i = 0; i < len; ++i) {
        hash ^= (uint64_t)buf[i];
        hash *= 1099511628211ULL;
    }
    return hash;
}

static void PumpUiMessages(void) {
    if (g_ctx.headless || !g_ctx.hwnd) return;
    MSG msg;
    while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE)) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
}

static void UpdateExtractProgress(int pct, const wchar_t *status) {
    g_ctx.extractPercent = pct;
    if (status) SafeCopyW(g_ctx.extractStatus, 256, status);
    g_ctx.totalElapsedMs = GetTickCount64() - g_ctx.startTick;
    if (!g_ctx.headless && g_ctx.hwnd) {
        InvalidateRect(g_ctx.hwnd, NULL, FALSE);
        UpdateWindow(g_ctx.hwnd);
        PumpUiMessages();
    }
}

static int DetectEmbeddedOverlay(void) {
    DWORD n = GetModuleFileNameW(NULL, g_ctx.selfExe, MAX_PATH * 2);
    if (n == 0 || n >= MAX_PATH * 2) return 0;

    HANDLE h = CreateFileW(
        g_ctx.selfExe,
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        NULL,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;

    LARGE_INTEGER sz;
    if (!GetFileSizeEx(h, &sz) || sz.QuadPart < 1024) {
        CloseHandle(h);
        return 0;
    }

    LARGE_INTEGER pos;
    pos.QuadPart = sz.QuadPart - 32;
    unsigned char raw[32];
    DWORD got = 0;
    if (!SetFilePointerEx(h, pos, NULL, FILE_BEGIN) || !ReadFile(h, raw, 32, &got, NULL) || got != 32) {
        CloseHandle(h);
        return 0;
    }

    if (memcmp(raw + 24, OVERLAY_MAGIC, 8) != 0) {
        CloseHandle(h);
        return 0;
    }

    uint64_t off = ReadU64Le(raw);
    uint64_t psize = ReadU64Le(raw + 8);
    uint64_t phash = ReadU64Le(raw + 16);
    if (psize < 1024 || off == 0 || off + psize + 32 != (uint64_t)sz.QuadPart) {
        CloseHandle(h);
        return 0;
    }

    LARGE_INTEGER ppos;
    ppos.QuadPart = (LONGLONG)off;
    unsigned char mz[2] = { 0, 0 };
    if (!SetFilePointerEx(h, ppos, NULL, FILE_BEGIN) || !ReadFile(h, mz, 2, &got, NULL) || got != 2 || mz[0] != 'M' || mz[1] != 'Z') {
        CloseHandle(h);
        return 0;
    }

    CloseHandle(h);
    g_ctx.hasEmbeddedOverlay = 1;
    g_ctx.overlayOffset = off;
    g_ctx.overlaySize = psize;
    g_ctx.overlayFnv1a = phash;
    return 1;
}

static int VerifyCachedPayload(const wchar_t *path, uint64_t expSize, uint64_t expHash) {
    HANDLE h = CreateFileW(
        path,
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_DELETE,
        NULL,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;

    LARGE_INTEGER sz;
    if (!GetFileSizeEx(h, &sz) || (uint64_t)sz.QuadPart != expSize) {
        CloseHandle(h);
        return 0;
    }

    unsigned char *buf = (unsigned char *)malloc(OVERLAY_CHUNK_BYTES);
    if (!buf) {
        CloseHandle(h);
        return 0;
    }

    uint64_t done = 0;
    uint64_t hash = 14695981039346656037ULL;
    int firstChunk = 1;
    int ok = 1;
    int lastPct = -1;

    while (done < expSize) {
        DWORD toRead = (DWORD)((expSize - done) > OVERLAY_CHUNK_BYTES ? OVERLAY_CHUNK_BYTES : (expSize - done));
        DWORD got = 0;
        if (!ReadFile(h, buf, toRead, &got, NULL) || got == 0) {
            ok = 0;
            break;
        }
        if (firstChunk) {
            firstChunk = 0;
            if (got < 2 || buf[0] != 'M' || buf[1] != 'Z') {
                ok = 0;
                break;
            }
        }
        hash = Fnv1aUpdate(hash, buf, got);
        done += got;
        int pct = (int)((done * 100ULL) / expSize);
        if (pct >= lastPct + 10 || pct == 100) {
            lastPct = pct;
            wchar_t st[128];
            _snwprintf(st, 127, L"Проверка модуля приложения: %d%%", pct);
            st[127] = L'\0';
            UpdateExtractProgress(pct, st);
        }
    }

    free(buf);
    CloseHandle(h);
    return ok && hash == expHash;
}

static void CleanupOldPayloadDirs(const wchar_t *baseRoot, const wchar_t *keepFolder) {
    wchar_t pattern[MAX_PATH * 2];
    _snwprintf(pattern, MAX_PATH * 2 - 1, L"%s\\app-*", baseRoot);
    pattern[MAX_PATH * 2 - 1] = L'\0';

    WIN32_FIND_DATAW fd;
    HANDLE hFind = FindFirstFileW(pattern, &fd);
    if (hFind == INVALID_HANDLE_VALUE) return;

    do {
        if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) continue;
        if (_wcsicmp(fd.cFileName, keepFolder) == 0) continue;

        wchar_t oldDir[MAX_PATH * 2];
        wchar_t oldExe[MAX_PATH * 2];
        wchar_t oldTmp[MAX_PATH * 2];
        _snwprintf(oldDir, MAX_PATH * 2 - 1, L"%s\\%s", baseRoot, fd.cFileName);
        _snwprintf(oldExe, MAX_PATH * 2 - 1, L"%s\\Urbex-T-Payload.exe", oldDir);
        _snwprintf(oldTmp, MAX_PATH * 2 - 1, L"%s\\Urbex-T-Payload.exe.tmp", oldDir);
        oldDir[MAX_PATH * 2 - 1] = L'\0';
        oldExe[MAX_PATH * 2 - 1] = L'\0';
        oldTmp[MAX_PATH * 2 - 1] = L'\0';

        DeleteFileW(oldTmp);
        DeleteFileW(oldExe);
        RemoveDirectoryW(oldDir);
    } while (FindNextFileW(hFind, &fd));

    FindClose(hFind);
}

static int TryExtractToRoot(const wchar_t *baseRoot, wchar_t *outPayloadPath, size_t outCap, DWORD *outErr) {
    if (outErr) *outErr = 0;

    if (!CreateDirectoryW(baseRoot, NULL)) {
        DWORD e = GetLastError();
        if (e != ERROR_ALREADY_EXISTS) {
            if (outErr) *outErr = e;
            return 0;
        }
    }

    wchar_t folderName[64];
    _snwprintf(folderName, 63, L"app-%016llx", (unsigned long long)g_ctx.overlayFnv1a);
    folderName[63] = L'\0';

    wchar_t appDir[MAX_PATH * 2];
    wchar_t finalPath[MAX_PATH * 2];
    wchar_t tmpPath[MAX_PATH * 2];
    _snwprintf(appDir, MAX_PATH * 2 - 1, L"%s\\%s", baseRoot, folderName);
    _snwprintf(finalPath, MAX_PATH * 2 - 1, L"%s\\Urbex-T-Payload.exe", appDir);
    _snwprintf(tmpPath, MAX_PATH * 2 - 1, L"%s\\Urbex-T-Payload.exe.tmp", appDir);
    appDir[MAX_PATH * 2 - 1] = L'\0';
    finalPath[MAX_PATH * 2 - 1] = L'\0';
    tmpPath[MAX_PATH * 2 - 1] = L'\0';

    if (!CreateDirectoryW(appDir, NULL)) {
        DWORD e = GetLastError();
        if (e != ERROR_ALREADY_EXISTS) {
            if (outErr) *outErr = e;
            return 0;
        }
    }

    if (VerifyCachedPayload(finalPath, g_ctx.overlaySize, g_ctx.overlayFnv1a)) {
        CleanupOldPayloadDirs(baseRoot, folderName);
        SafeCopyW(outPayloadPath, outCap, finalPath);
        return 1;
    }

    UpdateExtractProgress(0, L"Распаковка модуля приложения: 0%");

    HANDLE hSrc = CreateFileW(
        g_ctx.selfExe,
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        NULL,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (hSrc == INVALID_HANDLE_VALUE) {
        if (outErr) *outErr = GetLastError();
        return 0;
    }

    LARGE_INTEGER ppos;
    ppos.QuadPart = (LONGLONG)g_ctx.overlayOffset;
    if (!SetFilePointerEx(hSrc, ppos, NULL, FILE_BEGIN)) {
        DWORD e = GetLastError();
        CloseHandle(hSrc);
        if (outErr) *outErr = e;
        return 0;
    }

    HANDLE hDst = CreateFileW(
        tmpPath,
        GENERIC_WRITE,
        FILE_SHARE_READ,
        NULL,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    if (hDst == INVALID_HANDLE_VALUE) {
        DWORD e = GetLastError();
        CloseHandle(hSrc);
        if (outErr) *outErr = e;
        return 0;
    }

    unsigned char *buf = (unsigned char *)malloc(OVERLAY_CHUNK_BYTES);
    if (!buf) {
        CloseHandle(hSrc);
        CloseHandle(hDst);
        DeleteFileW(tmpPath);
        if (outErr) *outErr = ERROR_OUTOFMEMORY;
        return 0;
    }

    uint64_t remaining = g_ctx.overlaySize;
    uint64_t done = 0;
    uint64_t hash = 14695981039346656037ULL;
    int lastPct = -1;
    DWORD ioErr = 0;

    while (remaining > 0) {
        DWORD chunk = (DWORD)(remaining > OVERLAY_CHUNK_BYTES ? OVERLAY_CHUNK_BYTES : remaining);
        DWORD got = 0;
        if (!ReadFile(hSrc, buf, chunk, &got, NULL) || got == 0) {
            ioErr = GetLastError();
            if (ioErr == 0) ioErr = ERROR_HANDLE_EOF;
            break;
        }
        DWORD written = 0;
        if (!WriteFile(hDst, buf, got, &written, NULL) || written != got) {
            ioErr = GetLastError();
            if (ioErr == 0) ioErr = ERROR_WRITE_FAULT;
            break;
        }
        hash = Fnv1aUpdate(hash, buf, got);
        remaining -= got;
        done += got;

        int pct = (int)((done * 100ULL) / g_ctx.overlaySize);
        if (pct >= lastPct + 3 || pct == 100) {
            lastPct = pct;
            wchar_t st[128];
            _snwprintf(st, 127, L"Распаковка модуля приложения: %d%%", pct);
            st[127] = L'\0';
            UpdateExtractProgress(pct, st);
        }
    }

    free(buf);
    CloseHandle(hSrc);
    CloseHandle(hDst);

    if (ioErr != 0 || hash != g_ctx.overlayFnv1a) {
        DeleteFileW(tmpPath);
        if (outErr) *outErr = (ioErr != 0 ? ioErr : ERROR_CRC);
        return 0;
    }

    if (!MoveFileExW(tmpPath, finalPath, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        DWORD e = GetLastError();
        DeleteFileW(tmpPath);
        if (outErr) *outErr = e;
        return 0;
    }

    CleanupOldPayloadDirs(baseRoot, folderName);
    SafeCopyW(outPayloadPath, outCap, finalPath);
    return 1;
}

static int EnsureEmbeddedPayloadExtracted(void) {
    g_ctx.startTick = GetTickCount64();
    DWORD err1 = 0;
    if (TryExtractToRoot(g_ctx.logDir, g_ctx.targetExe, MAX_PATH * 2, &err1)) {
        g_ctx.extractPercent = -1;
        g_ctx.extractStatus[0] = L'\0';
        return 1;
    }

    /* Fallback to %TEMP%\UrbexT if %LOCALAPPDATA%\UrbexT cannot be written */
    wchar_t tempDir[MAX_PATH * 2];
    DWORD tn = GetTempPathW(MAX_PATH * 2, tempDir);
    DWORD err2 = 0;
    if (tn > 0 && tn < MAX_PATH * 2 - 16) {
        while (tn > 0 && (tempDir[tn - 1] == L'\\' || tempDir[tn - 1] == L'/')) {
            tempDir[--tn] = L'\0';
        }
        wchar_t tempRoot[MAX_PATH * 2];
        _snwprintf(tempRoot, MAX_PATH * 2 - 1, L"%s\\UrbexT", tempDir);
        tempRoot[MAX_PATH * 2 - 1] = L'\0';
        if (_wcsicmp(tempRoot, g_ctx.logDir) != 0) {
            if (TryExtractToRoot(tempRoot, g_ctx.targetExe, MAX_PATH * 2, &err2)) {
                g_ctx.extractPercent = -1;
                g_ctx.extractStatus[0] = L'\0';
                return 1;
            }
        }
    }

    g_ctx.extractPercent = -1;
    g_ctx.exitCodeValid = 1;
    g_ctx.exitCode = err2 != 0 ? err2 : err1;
    g_ctx.state = STATE_FAILED;
    g_ctx.totalElapsedMs = GetTickCount64() - g_ctx.startTick;

    wchar_t msg[256];
    _snwprintf(msg, 255, L"Не удалось подготовить модуль Urbex-T (ошибка Windows %lu)", (unsigned long)g_ctx.exitCode);
    msg[255] = L'\0';
    SafeCopyW(g_ctx.statusHeadline, 256, msg);
    EnterDiagnosticView(msg);
    return 0;
}

static void AppendFileTailToReport(const wchar_t *title, const wchar_t *path, size_t maxBytes, int filterHostKeys) {
    size_t len = 0;
    ULONGLONG total = 0;
    char *raw = ReadFileBytesShared(path, maxBytes, &len, &total);
    size_t pos = wcslen(g_ctx.reportText);

    if (!raw || len == 0) {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"\r\n--- %s ---\r\n(файл отсутствует или пуст: %s)\r\n", title, path);
        free(raw);
        return;
    }

    wchar_t *wtext = Utf8ToWideAlloc(raw, len);
    free(raw);
    if (!wtext) return;

    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"\r\n--- %s (%llu байт) ---\r\n", title, total);

    if (!filterHostKeys) {
        /* Normalize LF to CRLF for Win32 EDIT control */
        for (const wchar_t *p = wtext; *p && pos + 3 < g_ctx.reportCap; ++p) {
            if (*p == L'\r') continue;
            if (*p == L'\n') {
                g_ctx.reportText[pos++] = L'\r';
                g_ctx.reportText[pos++] = L'\n';
            } else {
                g_ctx.reportText[pos++] = *p;
            }
        }
        g_ctx.reportText[pos] = L'\0';
        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"\r\n");
    } else {
        /* Keep key error/bundle lines plus the last ~35 lines of host_trace.log */
        wchar_t *lines[256];
        int totalLines = 0;
        int matched = 0;
        wchar_t *p = wtext;
        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"[Ключевые строки]\r\n");
        while (*p && pos + 4 < g_ctx.reportCap) {
            wchar_t *eol = p;
            while (*eol && *eol != L'\n' && *eol != L'\r') ++eol;
            wchar_t saved = *eol;
            *eol = L'\0';

            if (p[0]) {
                if (totalLines < 256) {
                    lines[totalLines++] = p;
                } else {
                    memmove(lines, lines + 1, sizeof(lines[0]) * 255);
                    lines[255] = p;
                }

                if (ContainsInsensitiveW(p, L"error") ||
                    ContainsInsensitiveW(p, L"fail") ||
                    ContainsInsensitiveW(p, L"exception") ||
                    ContainsInsensitiveW(p, L"denied") ||
                    ContainsInsensitiveW(p, L"not found") ||
                    ContainsInsensitiveW(p, L"missing") ||
                    ContainsInsensitiveW(p, L"corrupt") ||
                    ContainsInsensitiveW(p, L"extract") ||
                    ContainsInsensitiveW(p, L"0x800") ||
                    ContainsInsensitiveW(p, L"fatal")) {
                    if (matched < 40) {
                        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, p);
                        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"\r\n");
                        matched++;
                    }
                }
            }

            if (saved == L'\0') break;
            p = eol + 1;
            while (*p == L'\n' || *p == L'\r') ++p;
        }
        if (matched == 0) {
            AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"(явных слов error/fail в хвосте не найдено)\r\n");
        }
        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"[Последние строки host_trace.log]\r\n");
        int start = totalLines > 35 ? (totalLines - 35) : 0;
        for (int i = start; i < totalLines && pos + 4 < g_ctx.reportCap; ++i) {
            AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, lines[i]);
            AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"\r\n");
        }
    }

    free(wtext);
}

static void BuildDiagnosticReport(const wchar_t *reason) {
    if (!g_ctx.reportText) {
        g_ctx.reportCap = REPORT_BUF_CHARS;
        g_ctx.reportText = (wchar_t *)calloc(g_ctx.reportCap, sizeof(wchar_t));
        if (!g_ctx.reportText) return;
    }
    g_ctx.reportText[0] = L'\0';
    size_t pos = 0;

    SYSTEMTIME st;
    GetLocalTime(&st);

    ULONGLONG fileBytes = 0;
    WIN32_FILE_ATTRIBUTE_DATA fad;
    const wchar_t *primaryExe = g_ctx.hasEmbeddedOverlay ? g_ctx.selfExe : g_ctx.targetExe;
    if (GetFileAttributesExW(primaryExe, GetFileExInfoStandard, &fad)) {
        fileBytes = (((ULONGLONG)fad.nFileSizeHigh) << 32) | (ULONGLONG)fad.nFileSizeLow;
    }

    AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"=== ОТЧЁТ КОНТРОЛЯ ЗАПУСКА URBEX-T ===\r\n");
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos,
        L"Время: %04u-%02u-%02u %02u:%02u:%02u\r\n",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond);
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Причина: %s\r\n", reason ? reason : L"(не указана)");
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Файл: %s\r\n", primaryExe);
    if (g_ctx.hasEmbeddedOverlay && g_ctx.targetExe[0]) {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Модуль: %s\r\n", g_ctx.targetExe);
    }
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Размер EXE: %llu байт\r\n", fileBytes);
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Попытка: #%d | Режим: %s\r\n",
        g_ctx.attemptNumber, g_ctx.currentUseSoftwareRender ? L"Software Render (--software-render)" : L"Обычный");
    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Прошло времени: %.1f с\r\n",
        (double)g_ctx.totalElapsedMs / 1000.0);

    if (g_ctx.exitCodeValid) {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos,
            L"Код завершения: %lu (0x%08lX)\r\nРасшифровка: %s\r\n",
            (unsigned long)g_ctx.exitCode,
            (unsigned long)g_ctx.exitCode,
            DescribeExitCode(g_ctx.exitCode));
    } else {
        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Код завершения: процесс ещё работает\r\n");
    }

    if (g_ctx.lastStep <= 0) {
        AppendW(g_ctx.reportText, g_ctx.reportCap, &pos,
            L"Последний этап: ДО ВХОДА В Program.Main (0/12)\r\n"
            L"Вывод: сбой произошёл ещё на уровне загрузчика .NET single-file (до запуска кода Urbex-T).\r\n");
    } else {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos,
            L"Последний этап: %02d/12 [%s] %s\r\n",
            g_ctx.lastStep, g_ctx.lastCode, g_ctx.lastDesc);
    }

    if (g_ctx.hasErrorLine) {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos,
            L"Зафиксированная ошибка: [%s] %s — %s\r\n",
            g_ctx.errorSource, g_ctx.errorType, g_ctx.errorMsg);
    }

    if (g_ctx.attempt1Note[0]) {
        AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Предыдущая попытка: %s\r\n", g_ctx.attempt1Note);
    }

    AppendFormatW(g_ctx.reportText, g_ctx.reportCap, &pos, L"Папка логов: %s\r\n", g_ctx.logDir);

    AppendFileTailToReport(L"launch-state.txt", g_ctx.stageFile, 4096, 0);
    AppendFileTailToReport(L"crash.log (хвост)", g_ctx.crashLogFile, 8192, 0);
    AppendFileTailToReport(L"child_stdio.log (stdout/stderr)", g_ctx.stdioFile, 4096, 0);
    AppendFileTailToReport(L"host_trace.log (анализ загрузчика .NET)", g_ctx.hostTraceFile, 49152, 1);

    WriteUtf8File(g_ctx.reportFile, g_ctx.reportText);
}

static void LayoutControls(HWND hwnd) {
    RECT rc;
    GetClientRect(hwnd, &rc);
    int w = rc.right - rc.left;
    int h = rc.bottom - rc.top;
    int pad = S(18);
    int btnH = S(32);
    int btnY = h - pad - btnH;

    if (g_ctx.state == STATE_FAILED || g_ctx.reportExpanded) {
        int editTop = S(124);
        int editH = btnY - editTop - S(12);
        if (editH < S(60)) editH = S(60);
        MoveWindow(g_ctx.editReport, pad, editTop, w - pad * 2, editH, TRUE);
        ShowWindow(g_ctx.editReport, SW_SHOW);

        int x = pad;
        MoveWindow(g_ctx.btnCopy, x, btnY, S(156), btnH, TRUE);
        ShowWindow(g_ctx.btnCopy, SW_SHOW);
        x += S(156) + S(8);

        MoveWindow(g_ctx.btnOpenLogs, x, btnY, S(150), btnH, TRUE);
        ShowWindow(g_ctx.btnOpenLogs, SW_SHOW);
        x += S(150) + S(8);

        if (!g_ctx.softwareRenderTried && g_ctx.state == STATE_FAILED) {
            MoveWindow(g_ctx.btnRetrySafe, x, btnY, S(162), btnH, TRUE);
            ShowWindow(g_ctx.btnRetrySafe, SW_SHOW);
        } else {
            ShowWindow(g_ctx.btnRetrySafe, SW_HIDE);
        }

        ShowWindow(g_ctx.btnReportNow, SW_HIDE);
        MoveWindow(g_ctx.btnClose, w - pad - S(110), btnY, S(110), btnH, TRUE);
        ShowWindow(g_ctx.btnClose, SW_SHOW);
    } else if (g_ctx.state == STATE_STALLED) {
        ShowWindow(g_ctx.editReport, SW_HIDE);
        ShowWindow(g_ctx.btnCopy, SW_HIDE);
        ShowWindow(g_ctx.btnRetrySafe, SW_HIDE);

        MoveWindow(g_ctx.btnReportNow, pad, btnY, S(170), btnH, TRUE);
        ShowWindow(g_ctx.btnReportNow, SW_SHOW);
        MoveWindow(g_ctx.btnOpenLogs, pad + S(178), btnY, S(150), btnH, TRUE);
        ShowWindow(g_ctx.btnOpenLogs, SW_SHOW);
        MoveWindow(g_ctx.btnClose, w - pad - S(110), btnY, S(110), btnH, TRUE);
        ShowWindow(g_ctx.btnClose, SW_SHOW);
    } else {
        ShowWindow(g_ctx.editReport, SW_HIDE);
        ShowWindow(g_ctx.btnCopy, SW_HIDE);
        ShowWindow(g_ctx.btnOpenLogs, SW_HIDE);
        ShowWindow(g_ctx.btnRetrySafe, SW_HIDE);
        ShowWindow(g_ctx.btnReportNow, SW_HIDE);
        ShowWindow(g_ctx.btnClose, SW_HIDE);
    }
}

static void ResizeClientCentered(HWND hwnd, int clientW, int clientH) {
    DWORD style = (DWORD)GetWindowLongPtrW(hwnd, GWL_STYLE);
    RECT r = { 0, 0, S(clientW), S(clientH) };
    AdjustWindowRect(&r, style, FALSE);
    int winW = r.right - r.left;
    int winH = r.bottom - r.top;

    RECT wa;
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    int x = wa.left + ((wa.right - wa.left) - winW) / 2;
    int y = wa.top + ((wa.bottom - wa.top) - winH) / 2;
    SetWindowPos(hwnd, NULL, x, y, winW, winH, SWP_NOZORDER | SWP_NOACTIVATE);
    LayoutControls(hwnd);
}

static void EnterDiagnosticView(const wchar_t *reason) {
    g_ctx.reportExpanded = 1;
    BuildDiagnosticReport(reason);
    if (g_ctx.headless) {
        WriteStdOutUtf8(g_ctx.reportText ? g_ctx.reportText : L"Diagnostic report failed to generate\r\n");
        return;
    }
    if (g_ctx.hwnd) {
        ResizeClientCentered(g_ctx.hwnd, 660, 470);
        SetWindowTextW(g_ctx.editReport, g_ctx.reportText ? g_ctx.reportText : L"");
        InvalidateRect(g_ctx.hwnd, NULL, TRUE);
    }
}

static void ResetAttemptState(int useSoftwareRender) {
    g_ctx.attemptNumber++;
    g_ctx.currentUseSoftwareRender = useSoftwareRender;
    if (useSoftwareRender) g_ctx.softwareRenderTried = 1;
    g_ctx.exitCodeValid = 0;
    g_ctx.exitCode = 0;
    g_ctx.stalledAlertShown = 0;
    g_ctx.lastStep = 0;
    g_ctx.lastCode[0] = L'\0';
    SafeCopyW(g_ctx.lastDesc, MAX_LINE_LEN, L"Ожидание инициализации загрузчика .NET...");
    g_ctx.hasErrorLine = 0;
    g_ctx.errorSource[0] = L'\0';
    g_ctx.errorType[0] = L'\0';
    g_ctx.errorMsg[0] = L'\0';
    g_ctx.historyCount = 0;
    g_ctx.startTick = GetTickCount64();
    g_ctx.lastStageTick = g_ctx.startTick;
    g_ctx.state = STATE_LAUNCHING;
    g_ctx.reportExpanded = 0;

    if (useSoftwareRender) {
        SafeCopyW(g_ctx.statusHeadline, 256, L"Повторный запуск в безопасном режиме (--software-render)...");
    } else {
        SafeCopyW(g_ctx.statusHeadline, 256, L"Поэтапный запуск Urbex-T...");
    }

    /* Reset per-attempt files */
    DeleteFileW(g_ctx.stageFile);
    DeleteFileW(g_ctx.hostTraceFile);
    DeleteFileW(g_ctx.stdioFile);
    HANDLE hf = CreateFileW(g_ctx.stageFile, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (hf != INVALID_HANDLE_VALUE) CloseHandle(hf);
}

static int StartTargetProcess(int useSoftwareRender) {
    if (g_ctx.childProcess) {
        CloseHandle(g_ctx.childProcess);
        g_ctx.childProcess = NULL;
        g_ctx.childRunning = 0;
    }

    ResetAttemptState(useSoftwareRender);

    /* Build command line carefully (quoted Unicode paths) */
    wchar_t cmdLine[4096];
    cmdLine[0] = L'\0';
    size_t pos = 0;
    AppendFormatW(cmdLine, 4096, &pos, L"\"%s\" --stage-file \"%s\"", g_ctx.targetExe, g_ctx.stageFile);
    if (useSoftwareRender && !ContainsInsensitiveW(g_ctx.extraArgs, L"--software-render")) {
        AppendW(cmdLine, 4096, &pos, L" --software-render");
    }
    if (g_ctx.extraArgs[0]) {
        AppendFormatW(cmdLine, 4096, &pos, L" %s", g_ctx.extraArgs);
    }

    SECURITY_ATTRIBUTES sa;
    sa.nLength = sizeof(sa);
    sa.lpSecurityDescriptor = NULL;
    sa.bInheritHandle = TRUE;

    HANDLE hStdOut = CreateFileW(
        g_ctx.stdioFile,
        GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        &sa,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        NULL);
    HANDLE hStdIn = CreateFileW(
        L"NUL",
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        &sa,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        NULL);

    /* Save & set COREHOST_TRACE only for the spawned child */
    wchar_t prevTrace[64];
    wchar_t prevTraceFile[MAX_PATH * 2];
    DWORD hasPrevTrace = GetEnvironmentVariableW(L"COREHOST_TRACE", prevTrace, 64);
    DWORD hasPrevTraceFile = GetEnvironmentVariableW(L"COREHOST_TRACEFILE", prevTraceFile, MAX_PATH * 2);

    SetEnvironmentVariableW(L"COREHOST_TRACE", L"1");
    SetEnvironmentVariableW(L"COREHOST_TRACEFILE", g_ctx.hostTraceFile);

    STARTUPINFOW si;
    ZeroMemory(&si, sizeof(si));
    si.cb = sizeof(si);
    if (hStdOut != INVALID_HANDLE_VALUE && hStdIn != INVALID_HANDLE_VALUE) {
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdOutput = hStdOut;
        si.hStdError = hStdOut;
        si.hStdInput = hStdIn;
    }

    PROCESS_INFORMATION pi;
    ZeroMemory(&pi, sizeof(pi));

    BOOL ok = CreateProcessW(
        g_ctx.targetExe,
        cmdLine,
        NULL,
        NULL,
        (si.dwFlags & STARTF_USESTDHANDLES) ? TRUE : FALSE,
        0,
        NULL,
        g_ctx.targetDir[0] ? g_ctx.targetDir : NULL,
        &si,
        &pi);

    DWORD createErr = ok ? 0 : GetLastError();

    /* Restore parent environment immediately */
    SetEnvironmentVariableW(L"COREHOST_TRACE", hasPrevTrace > 0 ? prevTrace : NULL);
    SetEnvironmentVariableW(L"COREHOST_TRACEFILE", hasPrevTraceFile > 0 ? prevTraceFile : NULL);

    if (hStdOut != INVALID_HANDLE_VALUE) CloseHandle(hStdOut);
    if (hStdIn != INVALID_HANDLE_VALUE) CloseHandle(hStdIn);

    if (!ok) {
        g_ctx.exitCodeValid = 1;
        g_ctx.exitCode = createErr;
        g_ctx.state = STATE_FAILED;
        g_ctx.totalElapsedMs = 0;
        wchar_t msg[256];
        _snwprintf(msg, 255, L"Windows не смог запустить процесс (код ошибки %lu)", (unsigned long)createErr);
        msg[255] = L'\0';
        SafeCopyW(g_ctx.statusHeadline, 256, msg);
        EnterDiagnosticView(msg);
        return 0;
    }

    CloseHandle(pi.hThread);
    g_ctx.childProcess = pi.hProcess;
    g_ctx.childPid = pi.dwProcessId;
    g_ctx.childRunning = 1;

    if (!g_ctx.headless && g_ctx.hwnd) {
        ResizeClientCentered(g_ctx.hwnd, 480, 250);
        InvalidateRect(g_ctx.hwnd, NULL, TRUE);
    }
    return 1;
}

static void HandleLaunchSuccess(void) {
    g_ctx.state = STATE_SUCCESS;
    g_ctx.totalElapsedMs = GetTickCount64() - g_ctx.startTick;

    /* Clean noisy trace files on clean startup (best effort) */
    DeleteFileW(g_ctx.hostTraceFile);
    DeleteFileW(g_ctx.stdioFile);

    if (g_ctx.currentUseSoftwareRender) {
        _snwprintf(g_ctx.statusHeadline, 255,
            L"Запущено в безопасном режиме (%.1f с)", (double)g_ctx.totalElapsedMs / 1000.0);
    } else {
        _snwprintf(g_ctx.statusHeadline, 255,
            L"Urbex-T успешно запущен (%.1f с)", (double)g_ctx.totalElapsedMs / 1000.0);
    }
    g_ctx.statusHeadline[255] = L'\0';

    if (g_ctx.childProcess) {
        CloseHandle(g_ctx.childProcess);
        g_ctx.childProcess = NULL;
    }
    g_ctx.childRunning = 0;

    if (g_ctx.headless) {
        wchar_t okMsg[512];
        _snwprintf(okMsg, 511, L"Monitor OK: stage=%02d [%s] elapsed=%.1fs exe=%s\r\n",
            g_ctx.lastStep, g_ctx.lastCode, (double)g_ctx.totalElapsedMs / 1000.0, g_ctx.targetExe);
        okMsg[511] = L'\0';
        WriteStdOutUtf8(okMsg);
        return;
    }

    if (g_ctx.hwnd) {
        KillTimer(g_ctx.hwnd, TIMER_POLL_ID);
        SetTimer(g_ctx.hwnd, TIMER_AUTOCLOSE_ID, AUTOCLOSE_DELAY_MS, NULL);
        LayoutControls(g_ctx.hwnd);
        InvalidateRect(g_ctx.hwnd, NULL, TRUE);
    }
}

static void HandleLaunchFailure(const wchar_t *reason) {
    g_ctx.totalElapsedMs = GetTickCount64() - g_ctx.startTick;
    if (g_ctx.childProcess) {
        CloseHandle(g_ctx.childProcess);
        g_ctx.childProcess = NULL;
    }
    g_ctx.childRunning = 0;

    /* Auto-retry once with --software-render if CLR started (step >= 3) in GUI mode */
    if (!g_ctx.headless && g_ctx.allowAutoRetry && !g_ctx.autoRetryAttempted &&
        !g_ctx.softwareRenderTried && g_ctx.lastStep >= 3) {
        g_ctx.autoRetryAttempted = 1;
        _snwprintf(g_ctx.attempt1Note, 511,
            L"Попытка #1 завершилась на этапе %02d [%s] с кодом 0x%08lX",
            g_ctx.lastStep, g_ctx.lastCode, (unsigned long)g_ctx.exitCode);
        g_ctx.attempt1Note[511] = L'\0';
        StartTargetProcess(1);
        return;
    }

    g_ctx.state = STATE_FAILED;
    if (g_ctx.lastStep <= 0) {
        SafeCopyW(g_ctx.statusHeadline, 256, L"Сбой до входа в программу (ошибка загрузки .NET)");
    } else {
        _snwprintf(g_ctx.statusHeadline, 255, L"Сбой на этапе %02d/12 (%s)", g_ctx.lastStep, g_ctx.lastCode);
        g_ctx.statusHeadline[255] = L'\0';
    }

    if (g_ctx.hwnd) {
        KillTimer(g_ctx.hwnd, TIMER_POLL_ID);
    }
    EnterDiagnosticView(reason);
}

static void CheckProgressTick(void) {
    if (!g_ctx.childRunning || !g_ctx.childProcess) return;

    PollStageFile();

    ULONGLONG elapsed = GetTickCount64() - g_ctx.startTick;
    g_ctx.totalElapsedMs = elapsed;

    DWORD waitRes = WaitForSingleObject(g_ctx.childProcess, 0);
    if (waitRes == WAIT_OBJECT_0) {
        DWORD ec = 0;
        GetExitCodeProcess(g_ctx.childProcess, &ec);
        g_ctx.exitCode = ec;
        g_ctx.exitCodeValid = 1;

        /* Final poll right after exit to flush the very last line */
        PollStageFile();

        if (g_ctx.targetIsSelfCheck) {
            if (ec == 0 && (wcscmp(g_ctx.lastCode, L"SELF_CHECK_OK") == 0 || g_ctx.lastStep >= 12)) {
                HandleLaunchSuccess();
            } else {
                HandleLaunchFailure(ec != 0 ? L"Самопроверка завершилась с ошибкой" : L"Самопроверка не дошла до этапа SELF_CHECK_OK");
            }
        } else {
            if (ec == 0 && g_ctx.lastStep >= 12) {
                HandleLaunchSuccess();
            } else if (ec == 0) {
                HandleLaunchFailure(L"Процесс тихо завершился с кодом 0 до отрисовки главного окна");
            } else {
                HandleLaunchFailure(L"Процесс аварийно завершился до отрисовки главного окна");
            }
        }
        return;
    }

    /* Process is still alive */
    if (!g_ctx.targetIsSelfCheck && g_ctx.lastStep >= 12 &&
        (wcscmp(g_ctx.lastCode, L"FIRST_FRAME_OK") == 0 || wcscmp(g_ctx.lastCode, L"SELF_CHECK_OK") == 0)) {
        HandleLaunchSuccess();
        return;
    }

    if (elapsed >= (ULONGLONG)(g_ctx.headless ? HEADLESS_TIMEOUT_MS : STALL_TIMEOUT_MS)) {
        if (g_ctx.headless) {
            TerminateProcess(g_ctx.childProcess, 258);
            g_ctx.exitCodeValid = 1;
            g_ctx.exitCode = 258;
            HandleLaunchFailure(L"Превышен таймаут ожидания самопроверки");
        } else if (!g_ctx.stalledAlertShown) {
            g_ctx.stalledAlertShown = 1;
            g_ctx.state = STATE_STALLED;
            if (g_ctx.lastStep <= 0) {
                SafeCopyW(g_ctx.statusHeadline, 256, L"Загрузка идёт дольше 30 с (ещё до входа в Program.Main)");
            } else {
                _snwprintf(g_ctx.statusHeadline, 255,
                    L"Ожидание дольше 30 с на этапе %02d/12 (%s)", g_ctx.lastStep, g_ctx.lastCode);
                g_ctx.statusHeadline[255] = L'\0';
            }
            LayoutControls(g_ctx.hwnd);
            InvalidateRect(g_ctx.hwnd, NULL, TRUE);
        }
    }

    if (!g_ctx.headless && g_ctx.hwnd && !g_ctx.reportExpanded && g_ctx.state == STATE_LAUNCHING) {
        InvalidateRect(g_ctx.hwnd, NULL, FALSE);
    }
}

static void CopyReportToClipboard(HWND hwnd) {
    if (!g_ctx.reportText) return;
    size_t bytes = (wcslen(g_ctx.reportText) + 1) * sizeof(wchar_t);
    if (!OpenClipboard(hwnd)) return;
    EmptyClipboard();
    HGLOBAL hg = GlobalAlloc(GMEM_MOVEABLE, bytes);
    if (hg) {
        void *ptr = GlobalLock(hg);
        if (ptr) {
            memcpy(ptr, g_ctx.reportText, bytes);
            GlobalUnlock(hg);
            SetClipboardData(CF_UNICODETEXT, hg);
        } else {
            GlobalFree(hg);
        }
    }
    CloseClipboard();
    g_ctx.copyFeedbackTicks = 15;
    SetWindowTextW(g_ctx.btnCopy, L"Скопировано ✓");
    InvalidateRect(g_ctx.btnCopy, NULL, TRUE);
}

static void OpenLogsFolder(void) {
    CreateDirectoryW(g_ctx.logDir, NULL);
    ShellExecuteW(g_ctx.hwnd, L"open", g_ctx.logDir, NULL, NULL, SW_SHOWNORMAL);
}

static void PaintMainWindow(HWND hwnd) {
    PAINTSTRUCT ps;
    HDC hdc = BeginPaint(hwnd, &ps);

    RECT rc;
    GetClientRect(hwnd, &rc);
    int w = rc.right - rc.left;
    int h = rc.bottom - rc.top;

    /* Background fill */
    FillRect(hdc, &rc, g_ctx.brushBg);

    /* Top accent strip */
    COLORREF accent = CLR_ACCENT_GREEN;
    if (g_ctx.state == STATE_FAILED) accent = CLR_ACCENT_RED;
    else if (g_ctx.state == STATE_STALLED || g_ctx.currentUseSoftwareRender) accent = CLR_ACCENT_AMBER;

    RECT topBar = { 0, 0, w, S(3) };
    HBRUSH topBrush = CreateSolidBrush(accent);
    FillRect(hdc, &topBar, topBrush);
    DeleteObject(topBrush);

    SetBkMode(hdc, TRANSPARENT);
    int pad = S(18);

    /* Title */
    SelectObject(hdc, g_ctx.fontTitle);
    SetTextColor(hdc, accent);
    RECT rTitle = { pad, S(14), w - pad, S(36) };
    DrawTextW(hdc, L"URBEX-T  ·  КОНТРОЛЬ ЗАПУСКА", -1, &rTitle, DT_LEFT | DT_SINGLELINE | DT_VCENTER);

    /* Target EXE name */
    SelectObject(hdc, g_ctx.fontBody);
    SetTextColor(hdc, CLR_TEXT_SECONDARY);
    const wchar_t *exeName = FileNameFromPath(g_ctx.hasEmbeddedOverlay ? g_ctx.selfExe : g_ctx.targetExe);
    RECT rExe = { pad, S(36), w - pad - S(80), S(54) };
    DrawTextW(hdc, exeName, -1, &rExe, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS);

    /* Elapsed time top right */
    wchar_t timeBuf[32];
    _snwprintf(timeBuf, 31, L"%.1f с", (double)g_ctx.totalElapsedMs / 1000.0);
    timeBuf[31] = L'\0';
    RECT rTime = { w - pad - S(80), S(36), w - pad, S(54) };
    DrawTextW(hdc, timeBuf, -1, &rTime, DT_RIGHT | DT_SINGLELINE);

    /* Main status headline */
    SelectObject(hdc, g_ctx.fontBold);
    SetTextColor(hdc, CLR_TEXT_PRIMARY);
    wchar_t headText[320];
    if (g_ctx.extractPercent >= 0) {
        SafeCopyW(headText, 320, g_ctx.extractStatus[0] ? g_ctx.extractStatus : L"Подготовка модуля приложения...");
    } else if (g_ctx.state == STATE_LAUNCHING) {
        if (g_ctx.lastStep <= 0) {
            SafeCopyW(headText, 320, g_ctx.currentUseSoftwareRender
                ? L"Повтор (--software-render): ожидание загрузчика .NET..."
                : L"Подготовка среды .NET и запуск приложения...");
        } else {
            _snwprintf(headText, 319, L"Этап %d/12: %s", g_ctx.lastStep, g_ctx.lastDesc);
            headText[319] = L'\0';
        }
    } else {
        SafeCopyW(headText, 320, g_ctx.statusHeadline);
    }
    RECT rHead = { pad, S(62), w - pad, S(84) };
    DrawTextW(hdc, headText, -1, &rHead, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS);

    /* Progress bar */
    RECT barOuter = { pad, S(90), w - pad, S(104) };
    HBRUSH borderBr = CreateSolidBrush(CLR_BORDER);
    FillRect(hdc, &barOuter, borderBr);
    DeleteObject(borderBr);

    RECT barInner = { barOuter.left + 1, barOuter.top + 1, barOuter.right - 1, barOuter.bottom - 1 };
    FillRect(hdc, &barInner, g_ctx.brushPanel);

    int innerW = barInner.right - barInner.left;
    int pct = 0;
    if (g_ctx.state == STATE_SUCCESS) {
        pct = 100;
    } else if (g_ctx.extractPercent >= 0) {
        pct = g_ctx.extractPercent;
    } else if (g_ctx.lastStep > 0) {
        pct = (g_ctx.lastStep * 100) / 12;
        if (pct > 96) pct = 96;
    } else {
        /* Subtle animated indeterminate fill while waiting for Program.Main */
        int anim = (int)((GetTickCount64() / 60) % 100);
        int fillW = innerW / 4;
        int startX = barInner.left + (innerW * anim) / 100 - fillW / 2;
        if (startX < barInner.left) startX = barInner.left;
        int endX = startX + fillW;
        if (endX > barInner.right) endX = barInner.right;
        if (g_ctx.state == STATE_FAILED) {
            startX = barInner.left;
            endX = barInner.right;
        }
        RECT seg = { startX, barInner.top, endX, barInner.bottom };
        HBRUSH fillBr = CreateSolidBrush(accent);
        FillRect(hdc, &seg, fillBr);
        DeleteObject(fillBr);
        pct = -1;
    }

    if (pct >= 0) {
        int fillW = (innerW * pct) / 100;
        if (fillW > 0) {
            RECT seg = { barInner.left, barInner.top, barInner.left + fillW, barInner.bottom };
            HBRUSH fillBr = CreateSolidBrush(accent);
            FillRect(hdc, &seg, fillBr);
            DeleteObject(fillBr);
        }
    }

    /* Compact stage log lines when not expanded */
    if (!g_ctx.reportExpanded && g_ctx.state != STATE_FAILED) {
        RECT box = { pad, S(116), w - pad, h - S(46) };
        HBRUSH brBorder2 = CreateSolidBrush(CLR_BORDER);
        FillRect(hdc, &box, brBorder2);
        DeleteObject(brBorder2);
        InflateRect(&box, -1, -1);
        FillRect(hdc, &box, g_ctx.brushPanel);

        SelectObject(hdc, g_ctx.fontMono);
        SetTextColor(hdc, CLR_TEXT_SECONDARY);
        int ly = box.top + S(7);
        int lineH = S(16);
        if (g_ctx.historyCount == 0) {
            RECT rl = { box.left + S(10), ly, box.right - S(10), ly + lineH };
            DrawTextW(hdc, L"[00] Ожидание первого отклика от Urbex-T...", -1, &rl, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS);
        } else {
            int maxShow = (box.bottom - box.top - S(10)) / lineH;
            if (maxShow < 1) maxShow = 1;
            int start = g_ctx.historyCount > maxShow ? (g_ctx.historyCount - maxShow) : 0;
            for (int i = start; i < g_ctx.historyCount; ++i) {
                RECT rl = { box.left + S(10), ly, box.right - S(10), ly + lineH };
                if (i == g_ctx.historyCount - 1) SetTextColor(hdc, CLR_TEXT_PRIMARY);
                else SetTextColor(hdc, CLR_TEXT_SECONDARY);
                DrawTextW(hdc, g_ctx.history[i], -1, &rl, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS);
                ly += lineH;
            }
        }

        if (g_ctx.state != STATE_STALLED) {
            SelectObject(hdc, g_ctx.fontBody);
            SetTextColor(hdc, CLR_TEXT_SECONDARY);
            RECT rFoot = { pad, h - S(34), w - pad, h - S(12) };
            const wchar_t *hint = (g_ctx.state == STATE_SUCCESS)
                ? L"Готово — окно контроля закроется автоматически."
                : L"Автоматически закроется после запуска главного окна.";
            DrawTextW(hdc, hint, -1, &rFoot, DT_LEFT | DT_SINGLELINE | DT_VCENTER);
        }
    } else if (g_ctx.state == STATE_FAILED) {
        SelectObject(hdc, g_ctx.fontBody);
        SetTextColor(hdc, CLR_TEXT_SECONDARY);
        RECT rSub = { pad, S(106), w - pad, S(122) };
        wchar_t sub[256];
        _snwprintf(sub, 255, L"Отчёт сохранён: %s", g_ctx.reportFile);
        sub[255] = L'\0';
        DrawTextW(hdc, sub, -1, &rSub, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS);
    }

    EndPaint(hwnd, &ps);
}

static void DrawTacticalButton(DRAWITEMSTRUCT *dis) {
    RECT rc = dis->rcItem;
    int pressed = (dis->itemState & ODS_SELECTED) != 0;
    int isPrimary = (dis->CtlID == IDC_BTN_COPY || dis->CtlID == IDC_BTN_RETRY_SAFE);

    COLORREF bg = isPrimary ? CLR_BTN_PRIMARY : CLR_BTN_BG;
    COLORREF border = isPrimary ? CLR_ACCENT_GREEN : CLR_BORDER;
    if (pressed) {
        bg = isPrimary ? RGB(0x2B, 0x4B, 0x39) : RGB(0x28, 0x33, 0x2F);
    }

    HBRUSH brBorder = CreateSolidBrush(border);
    FillRect(dis->hDC, &rc, brBorder);
    DeleteObject(brBorder);

    InflateRect(&rc, -1, -1);
    HBRUSH brBg = CreateSolidBrush(bg);
    FillRect(dis->hDC, &rc, brBg);
    DeleteObject(brBg);

    wchar_t text[128];
    GetWindowTextW(dis->hwndItem, text, 127);
    text[127] = L'\0';

    SelectObject(dis->hDC, g_ctx.fontBody);
    SetBkMode(dis->hDC, TRANSPARENT);
    SetTextColor(dis->hDC, CLR_TEXT_PRIMARY);
    DrawTextW(dis->hDC, text, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
        case WM_CREATE: {
            g_ctx.hwnd = hwnd;
            {
                HDC hdc = GetDC(hwnd);
                g_ctx.dpi = hdc ? (int)GetDeviceCaps(hdc, LOGPIXELSY) : 96;
                if (hdc) ReleaseDC(hwnd, hdc);
            }
            if (g_ctx.dpi <= 0) g_ctx.dpi = 96;
            ApplyDarkTitleBar(hwnd);

            g_ctx.brushBg = CreateSolidBrush(CLR_BG);
            g_ctx.brushPanel = CreateSolidBrush(CLR_PANEL);

            g_ctx.fontTitle = CreateFontW(-S(13), 0, 0, 0, FW_BOLD, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
            g_ctx.fontBold = CreateFontW(-S(13), 0, 0, 0, FW_SEMIBOLD, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
            g_ctx.fontBody = CreateFontW(-S(12), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
            g_ctx.fontMono = CreateFontW(-S(11), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                FIXED_PITCH | FF_MODERN, L"Consolas");

            g_ctx.editReport = CreateWindowExW(
                WS_EX_CLIENTEDGE, L"EDIT", L"",
                WS_CHILD | ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | ES_AUTOHSCROLL | WS_VSCROLL | WS_HSCROLL,
                0, 0, 10, 10, hwnd, (HMENU)IDC_REPORT_EDIT, NULL, NULL);
            SendMessageW(g_ctx.editReport, WM_SETFONT, (WPARAM)g_ctx.fontMono, TRUE);

            g_ctx.btnCopy = CreateWindowExW(0, L"BUTTON", L"Скопировать отчёт",
                WS_CHILD | BS_OWNERDRAW, 0, 0, 10, 10, hwnd, (HMENU)IDC_BTN_COPY, NULL, NULL);
            g_ctx.btnOpenLogs = CreateWindowExW(0, L"BUTTON", L"Открыть папку логов",
                WS_CHILD | BS_OWNERDRAW, 0, 0, 10, 10, hwnd, (HMENU)IDC_BTN_OPEN_LOGS, NULL, NULL);
            g_ctx.btnRetrySafe = CreateWindowExW(0, L"BUTTON", L"Запуск (safe-mode)",
                WS_CHILD | BS_OWNERDRAW, 0, 0, 10, 10, hwnd, (HMENU)IDC_BTN_RETRY_SAFE, NULL, NULL);
            g_ctx.btnReportNow = CreateWindowExW(0, L"BUTTON", L"Сформировать отчёт",
                WS_CHILD | BS_OWNERDRAW, 0, 0, 10, 10, hwnd, (HMENU)IDC_BTN_REPORT_NOW, NULL, NULL);
            g_ctx.btnClose = CreateWindowExW(0, L"BUTTON", L"Закрыть",
                WS_CHILD | BS_OWNERDRAW, 0, 0, 10, 10, hwnd, (HMENU)IDC_BTN_CLOSE, NULL, NULL);

            ResizeClientCentered(hwnd, 480, 250);
            SetTimer(hwnd, TIMER_INIT_ID, 20, NULL);
            return 0;
        }

        case WM_TIMER:
            if (wParam == TIMER_INIT_ID) {
                KillTimer(hwnd, TIMER_INIT_ID);
                if (g_ctx.hasEmbeddedOverlay) {
                    if (!EnsureEmbeddedPayloadExtracted()) {
                        return 0;
                    }
                }
                if (StartTargetProcess(g_ctx.currentUseSoftwareRender)) {
                    SetTimer(hwnd, TIMER_POLL_ID, 80, NULL);
                }
            } else if (wParam == TIMER_POLL_ID) {
                if (g_ctx.copyFeedbackTicks > 0) {
                    g_ctx.copyFeedbackTicks--;
                    if (g_ctx.copyFeedbackTicks == 0) {
                        SetWindowTextW(g_ctx.btnCopy, L"Скопировать отчёт");
                        InvalidateRect(g_ctx.btnCopy, NULL, TRUE);
                    }
                }
                CheckProgressTick();
            } else if (wParam == TIMER_AUTOCLOSE_ID) {
                KillTimer(hwnd, TIMER_AUTOCLOSE_ID);
                DestroyWindow(hwnd);
            }
            return 0;

        case WM_CTLCOLORSTATIC:
        case WM_CTLCOLOREDIT: {
            HDC hdc = (HDC)wParam;
            SetTextColor(hdc, CLR_TEXT_PRIMARY);
            SetBkColor(hdc, CLR_PANEL);
            return (LRESULT)g_ctx.brushPanel;
        }

        case WM_DRAWITEM: {
            DRAWITEMSTRUCT *dis = (DRAWITEMSTRUCT *)lParam;
            if (dis && dis->CtlType == ODT_BUTTON) {
                DrawTacticalButton(dis);
                return TRUE;
            }
            break;
        }

        case WM_COMMAND:
            switch (LOWORD(wParam)) {
                case IDC_BTN_COPY:
                    CopyReportToClipboard(hwnd);
                    return 0;
                case IDC_BTN_OPEN_LOGS:
                    OpenLogsFolder();
                    return 0;
                case IDC_BTN_RETRY_SAFE:
                    g_ctx.reportExpanded = 0;
                    StartTargetProcess(1);
                    SetTimer(hwnd, TIMER_POLL_ID, 80, NULL);
                    return 0;
                case IDC_BTN_REPORT_NOW:
                    g_ctx.state = STATE_FAILED;
                    EnterDiagnosticView(L"Отчёт запрошен вручную (запуск занял больше 30 с)");
                    return 0;
                case IDC_BTN_CLOSE:
                    DestroyWindow(hwnd);
                    return 0;
            }
            break;

        case WM_PAINT:
            PaintMainWindow(hwnd);
            return 0;

        case WM_DESTROY:
            KillTimer(hwnd, TIMER_POLL_ID);
            KillTimer(hwnd, TIMER_AUTOCLOSE_ID);
            if (g_ctx.childProcess) {
                CloseHandle(g_ctx.childProcess);
                g_ctx.childProcess = NULL;
            }
            if (g_ctx.fontTitle) DeleteObject(g_ctx.fontTitle);
            if (g_ctx.fontBold) DeleteObject(g_ctx.fontBold);
            if (g_ctx.fontBody) DeleteObject(g_ctx.fontBody);
            if (g_ctx.fontMono) DeleteObject(g_ctx.fontMono);
            if (g_ctx.brushBg) DeleteObject(g_ctx.brushBg);
            if (g_ctx.brushPanel) DeleteObject(g_ctx.brushPanel);
            PostQuitMessage(g_ctx.state == STATE_FAILED ? 1 : 0);
            return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

static int FindTargetExeInOwnDir(wchar_t *outPath, size_t cap) {
    wchar_t selfPath[MAX_PATH * 2];
    DWORD n = GetModuleFileNameW(NULL, selfPath, MAX_PATH * 2);
    if (n == 0 || n >= MAX_PATH * 2) return 0;

    const wchar_t *selfName = FileNameFromPath(selfPath);
    wchar_t selfDir[MAX_PATH * 2];
    DirFromPath(selfPath, selfDir, MAX_PATH * 2);

    wchar_t pattern[MAX_PATH * 2];
    _snwprintf(pattern, MAX_PATH * 2 - 1, L"%s\\Urbex-T*.exe", selfDir);
    pattern[MAX_PATH * 2 - 1] = L'\0';

    WIN32_FIND_DATAW fd;
    HANDLE hFind = FindFirstFileW(pattern, &fd);
    if (hFind == INVALID_HANDLE_VALUE) return 0;

    wchar_t bestName[MAX_PATH];
    bestName[0] = L'\0';
    do {
        if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) continue;
        if (_wcsicmp(fd.cFileName, selfName) == 0) continue;
        if (ContainsInsensitiveW(fd.cFileName, L"Monitor")) continue;
        if (ContainsInsensitiveW(fd.cFileName, L"Launcher")) continue;
        if (bestName[0] == L'\0' || _wcsicmp(fd.cFileName, bestName) > 0) {
            SafeCopyW(bestName, MAX_PATH, fd.cFileName);
        }
    } while (FindNextFileW(hFind, &fd));
    FindClose(hFind);

    if (!bestName[0]) return 0;
    _snwprintf(outPath, cap - 1, L"%s\\%s", selfDir, bestName);
    outPath[cap - 1] = L'\0';
    return 1;
}

static int PromptUserForTargetExe(wchar_t *outPath, size_t cap) {
    wchar_t buf[MAX_PATH * 2];
    buf[0] = L'\0';
    OPENFILENAMEW ofn;
    ZeroMemory(&ofn, sizeof(ofn));
    ofn.lStructSize = sizeof(ofn);
    ofn.lpstrFilter = L"Urbex-T EXE\0Urbex-T*.exe;*.exe\0Все файлы\0*.*\0\0";
    ofn.lpstrFile = buf;
    ofn.nMaxFile = (DWORD)(MAX_PATH * 2);
    ofn.lpstrTitle = L"Выберите файл Urbex-T-*.exe для контролируемого запуска";
    ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_HIDEREADONLY;
    if (!GetOpenFileNameW(&ofn)) return 0;
    SafeCopyW(outPath, cap, buf);
    return 1;
}

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, LPWSTR lpCmdLine, int nCmdShow) {
    (void)hPrevInstance;
    (void)lpCmdLine;
    (void)nCmdShow;

    ZeroMemory(&g_ctx, sizeof(g_ctx));
    g_ctx.allowAutoRetry = 1;
    g_ctx.extractPercent = -1;
    EnsureLogDirectory();
    DetectEmbeddedOverlay();

    int argc = 0;
    LPWSTR *argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    size_t extraPos = 0;

    if (argv) {
        for (int i = 1; i < argc; ++i) {
            if (_wcsicmp(argv[i], L"--headless") == 0) {
                g_ctx.headless = 1;
                g_ctx.allowAutoRetry = 0;
            } else if (_wcsicmp(argv[i], L"--no-retry") == 0) {
                g_ctx.allowAutoRetry = 0;
            } else if (_wcsicmp(argv[i], L"--software-render") == 0 && (g_ctx.hasEmbeddedOverlay || !g_ctx.targetExe[0])) {
                g_ctx.currentUseSoftwareRender = 1;
                g_ctx.softwareRenderTried = 1;
            } else if (!g_ctx.hasEmbeddedOverlay && !g_ctx.targetExe[0] && argv[i][0] != L'-') {
                SafeCopyW(g_ctx.targetExe, MAX_PATH * 2, argv[i]);
            } else {
                if (_wcsicmp(argv[i], L"--self-check") == 0) {
                    g_ctx.targetIsSelfCheck = 1;
                    if (g_ctx.hasEmbeddedOverlay) {
                        g_ctx.headless = 1;
                        g_ctx.allowAutoRetry = 0;
                    }
                }
                if (extraPos > 0) AppendW(g_ctx.extraArgs, 2048, &extraPos, L" ");
                if (wcschr(argv[i], L' ') != NULL) {
                    AppendFormatW(g_ctx.extraArgs, 2048, &extraPos, L"\"%s\"", argv[i]);
                } else {
                    AppendW(g_ctx.extraArgs, 2048, &extraPos, argv[i]);
                }
            }
        }
        LocalFree(argv);
    }

    if (g_ctx.hasEmbeddedOverlay) {
        /* Keep working directory at the user's original EXE folder */
        DirFromPath(g_ctx.selfExe, g_ctx.targetDir, MAX_PATH * 2);
        if (g_ctx.headless) {
            if (!EnsureEmbeddedPayloadExtracted()) {
                free(g_ctx.reportText);
                return 1;
            }
            if (!StartTargetProcess(g_ctx.currentUseSoftwareRender)) {
                free(g_ctx.reportText);
                return 1;
            }
            while (g_ctx.childRunning) {
                Sleep(50);
                CheckProgressTick();
            }
            free(g_ctx.reportText);
            return g_ctx.state == STATE_SUCCESS ? 0 : 1;
        }
    } else {
        if (!g_ctx.targetExe[0]) {
            if (!FindTargetExeInOwnDir(g_ctx.targetExe, MAX_PATH * 2)) {
                if (g_ctx.headless) {
                    WriteStdOutUtf8(L"Monitor ERROR: target executable not found.\r\n");
                    return 2;
                }
                if (!PromptUserForTargetExe(g_ctx.targetExe, MAX_PATH * 2)) {
                    return 0;
                }
            }
        }

        if (GetFileAttributesW(g_ctx.targetExe) == INVALID_FILE_ATTRIBUTES) {
            if (g_ctx.headless) {
                WriteStdOutUtf8(L"Monitor ERROR: specified target executable does not exist.\r\n");
                return 2;
            }
            MessageBoxW(NULL, L"Указанный файл Urbex-T не найден.", L"Urbex-T · Контроль запуска", MB_OK | MB_ICONERROR);
            return 2;
        }

        DirFromPath(g_ctx.targetExe, g_ctx.targetDir, MAX_PATH * 2);

        if (g_ctx.headless) {
            if (!StartTargetProcess(g_ctx.currentUseSoftwareRender)) {
                free(g_ctx.reportText);
                return 1;
            }
            while (g_ctx.childRunning) {
                Sleep(50);
                CheckProgressTick();
            }
            free(g_ctx.reportText);
            return g_ctx.state == STATE_SUCCESS ? 0 : 1;
        }
    }

    WNDCLASSEXW wc;
    ZeroMemory(&wc, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = WndProc;
    wc.hInstance = hInstance;
    wc.hIcon = LoadIconW(hInstance, MAKEINTRESOURCEW(1));
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    wc.hbrBackground = NULL;
    wc.lpszClassName = L"UrbexTStartupMonitorClass";
    RegisterClassExW(&wc);

    HWND hwnd = CreateWindowExW(
        0,
        wc.lpszClassName,
        L"Urbex-T · Контроль запуска",
        WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX,
        CW_USEDEFAULT, CW_USEDEFAULT, 500, 290,
        NULL, NULL, hInstance, NULL);
    if (!hwnd) return 1;

    ShowWindow(hwnd, SW_SHOW);
    UpdateWindow(hwnd);

    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    free(g_ctx.reportText);
    return (int)msg.wParam;
}
