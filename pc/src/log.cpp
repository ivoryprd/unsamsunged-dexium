#include "log.h"

#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <mutex>

namespace dx {

namespace {
std::mutex g_mutex;
FILE* g_file = nullptr;
const auto g_start = std::chrono::steady_clock::now();
}  // namespace

void log_to_file(const std::string& path) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_file) fclose(g_file);
    g_file = std::fopen(path.c_str(), "w");
}

void logf(const char* fmt, ...) {
    char msg[2048];
    va_list ap;
    va_start(ap, fmt);
    std::vsnprintf(msg, sizeof msg, fmt, ap);
    va_end(ap);
    double t = std::chrono::duration<double>(std::chrono::steady_clock::now() - g_start).count();
    std::lock_guard<std::mutex> lock(g_mutex);
    std::fprintf(stderr, "[%8.3f] %s\n", t, msg);
    if (g_file) {
        std::fprintf(g_file, "[%8.3f] %s\n", t, msg);
        std::fflush(g_file);
    }
}

}  // namespace dx
