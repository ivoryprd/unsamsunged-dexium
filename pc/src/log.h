#pragma once

#include <string>

namespace dx {

// Logs to stderr and, once set, to a log file (overwritten each run).
void log_to_file(const std::string& path);
void logf(const char* fmt, ...)
#if defined(__GNUC__)
    __attribute__((format(printf, 1, 2)))
#endif
    ;

}  // namespace dx
