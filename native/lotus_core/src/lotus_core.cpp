#include "lotus_core.h"

#include <chrono>
#include <cstdio>
#include <share.h>
#include <format>
#include <mutex>

namespace {
std::mutex g_mutex;
FILE* g_file = nullptr;

const char* level_name(int level) {
    switch (level) {
        case LOTUS_LOG_DEBUG: return "DEBUG";
        case LOTUS_LOG_WARN: return "WARN ";
        case LOTUS_LOG_ERROR: return "ERROR";
        default: return "INFO ";
    }
}
}  // namespace

LOTUS_API const char* lotus_version(void) { return LOTUS_VERSION; }

LOTUS_API int lotus_log_open(const wchar_t* path) {
    std::lock_guard lock(g_mutex);
    if (g_file) std::fclose(g_file);
    g_file = nullptr;
    if (!path) return -1;
    // outros processos podem ler o log enquanto o app roda. N: o preparo do engine (processo filho) nao herda o arquivo,
    // senao a proxima janela aberta ficava sem log enquanto ele rodasse
    g_file = _wfsopen(path, L"abN", _SH_DENYWR);
    return g_file ? 0 : -1;
}

LOTUS_API void lotus_log(int level, const char* message) {
    const auto now = std::chrono::floor<std::chrono::milliseconds>(std::chrono::system_clock::now());
    const auto line = std::format("{:%Y-%m-%d %H:%M:%S} {} {}\n", now, level_name(level), message ? message : "");
    std::lock_guard lock(g_mutex);
    if (!g_file) return;
    std::fwrite(line.data(), 1, line.size(), g_file);
    std::fflush(g_file);  // ponytail: flush por linha; bufferizar se o log virar gargalo
}

LOTUS_API void lotus_log_close(void) {
    std::lock_guard lock(g_mutex);
    if (g_file) std::fclose(g_file);
    g_file = nullptr;
}
