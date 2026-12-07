// Running child processes (used to drive adb for wired mode).
#pragma once

#include <memory>
#include <string>
#include <vector>

namespace dx {

struct RunResult {
    int exit_code = -1;
    std::string output;  // stdout + stderr
};

// Runs a program to completion and captures its output. exit_code -1 = could not start.
RunResult run_process(const std::vector<std::string>& args, int timeout_ms = 30000);

class ChildProcess {
public:
    ChildProcess();
    ~ChildProcess();
    ChildProcess(const ChildProcess&) = delete;
    ChildProcess& operator=(const ChildProcess&) = delete;
    // Starts a program with its output discarded (or passed through when `inherit_output`).
    bool start(const std::vector<std::string>& args, bool inherit_output = false);
    bool running();
    void kill();
    int wait();

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

// Finds an executable: next to this program, in $ANDROID_HOME/platform-tools, or on PATH.
std::string find_executable(const std::string& name, const std::string& self_dir);

}  // namespace dx
