#include "child_process.h"

#include <chrono>
#include <cstdlib>
#include <thread>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <fcntl.h>
#include <poll.h>
#include <signal.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>
#endif

namespace dx {

#ifdef _WIN32

namespace {

std::wstring widen(const std::string& s) {
    if (s.empty()) return {};
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), int(s.size()), nullptr, 0);
    std::wstring w(size_t(n), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), int(s.size()), w.data(), n);
    return w;
}

// Quotes one argument the way CommandLineToArgvW parses it.
std::wstring quote(const std::wstring& a) {
    if (!a.empty() && a.find_first_of(L" \t\"") == std::wstring::npos) return a;
    std::wstring out = L"\"";
    size_t bs = 0;
    for (wchar_t c : a) {
        if (c == L'\\') {
            bs++;
        } else if (c == L'"') {
            out.append(bs * 2 + 1, L'\\');
            out.push_back(c);
            bs = 0;
        } else {
            out.append(bs, L'\\');
            out.push_back(c);
            bs = 0;
        }
    }
    out.append(bs * 2, L'\\');
    out.push_back(L'"');
    return out;
}

std::wstring command_line(const std::vector<std::string>& args) {
    std::wstring cmd;
    for (auto& a : args) {
        if (!cmd.empty()) cmd.push_back(L' ');
        cmd += quote(widen(a));
    }
    return cmd;
}

}  // namespace

RunResult run_process(const std::vector<std::string>& args, int timeout_ms) {
    RunResult r;
    SECURITY_ATTRIBUTES sa{sizeof sa, nullptr, TRUE};
    HANDLE rd = nullptr, wr = nullptr;
    if (!CreatePipe(&rd, &wr, &sa, 0)) return r;
    SetHandleInformation(rd, HANDLE_FLAG_INHERIT, 0);
    STARTUPINFOW si{};
    si.cb = sizeof si;
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = wr;
    si.hStdError = wr;
    si.hStdInput = GetStdHandle(STD_INPUT_HANDLE);
    PROCESS_INFORMATION pi{};
    std::wstring cmd = command_line(args);
    if (!CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) {
        CloseHandle(rd);
        CloseHandle(wr);
        return r;
    }
    CloseHandle(wr);
    std::thread reader([&] {
        char buf[4096];
        DWORD n;
        while (ReadFile(rd, buf, sizeof buf, &n, nullptr) && n > 0) r.output.append(buf, n);
    });
    if (WaitForSingleObject(pi.hProcess, DWORD(timeout_ms)) == WAIT_TIMEOUT) TerminateProcess(pi.hProcess, 1);
    reader.join();
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    r.exit_code = int(code);
    CloseHandle(pi.hProcess);
    CloseHandle(pi.hThread);
    CloseHandle(rd);
    return r;
}

struct ChildProcess::Impl {
    PROCESS_INFORMATION pi{};
    HANDLE job = nullptr;
};

bool ChildProcess::start(const std::vector<std::string>& args, bool inherit_output) {
    impl_ = std::make_unique<Impl>();
    STARTUPINFOW si{};
    si.cb = sizeof si;
    HANDLE nul = INVALID_HANDLE_VALUE;
    if (!inherit_output) {
        SECURITY_ATTRIBUTES sa{sizeof sa, nullptr, TRUE};
        nul = CreateFileW(L"NUL", GENERIC_WRITE, FILE_SHARE_WRITE, &sa, OPEN_EXISTING, 0, nullptr);
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdOutput = nul;
        si.hStdError = nul;
        si.hStdInput = GetStdHandle(STD_INPUT_HANDLE);
    }
    std::wstring cmd = command_line(args);
    // A job object kills the child if this process dies, so no stray adb shells remain.
    impl_->job = CreateJobObjectW(nullptr, nullptr);
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION li{};
    li.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    SetInformationJobObject(impl_->job, JobObjectExtendedLimitInformation, &li, sizeof li);
    BOOL ok = CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &impl_->pi);
    if (nul != INVALID_HANDLE_VALUE) CloseHandle(nul);
    if (!ok) {
        impl_.reset();
        return false;
    }
    AssignProcessToJobObject(impl_->job, impl_->pi.hProcess);
    return true;
}

bool ChildProcess::running() {
    return impl_ && WaitForSingleObject(impl_->pi.hProcess, 0) == WAIT_TIMEOUT;
}

void ChildProcess::kill() {
    if (running()) TerminateProcess(impl_->pi.hProcess, 1);
}

int ChildProcess::wait() {
    if (!impl_) return -1;
    WaitForSingleObject(impl_->pi.hProcess, INFINITE);
    DWORD code = 1;
    GetExitCodeProcess(impl_->pi.hProcess, &code);
    return int(code);
}

ChildProcess::~ChildProcess() {
    if (!impl_) return;
    kill();
    CloseHandle(impl_->pi.hProcess);
    CloseHandle(impl_->pi.hThread);
    if (impl_->job) CloseHandle(impl_->job);
}

#else

RunResult run_process(const std::vector<std::string>& args, int timeout_ms) {
    RunResult r;
    int fds[2];
    if (pipe(fds) != 0) return r;
    pid_t pid = fork();
    if (pid < 0) {
        close(fds[0]);
        close(fds[1]);
        return r;
    }
    if (pid == 0) {
        dup2(fds[1], 1);
        dup2(fds[1], 2);
        close(fds[0]);
        close(fds[1]);
        std::vector<char*> argv;
        for (auto& a : args) argv.push_back(const_cast<char*>(a.c_str()));
        argv.push_back(nullptr);
        execvp(argv[0], argv.data());
        _exit(127);
    }
    close(fds[1]);
    auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
    char buf[4096];
    for (;;) {
        int left = int(std::chrono::duration_cast<std::chrono::milliseconds>(deadline - std::chrono::steady_clock::now()).count());
        if (left <= 0) {
            ::kill(pid, SIGKILL);
            break;
        }
        pollfd p{fds[0], POLLIN, 0};
        if (poll(&p, 1, left) <= 0) continue;
        ssize_t n = read(fds[0], buf, sizeof buf);
        if (n <= 0) break;
        r.output.append(buf, size_t(n));
    }
    close(fds[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
    if (r.exit_code == 127) r.exit_code = -1;
    return r;
}

struct ChildProcess::Impl {
    pid_t pid = -1;
    int status = -1;
    bool reaped = false;
};

bool ChildProcess::start(const std::vector<std::string>& args, bool inherit_output) {
    impl_ = std::make_unique<Impl>();
    pid_t pid = fork();
    if (pid < 0) {
        impl_.reset();
        return false;
    }
    if (pid == 0) {
        setpgid(0, 0);
        if (!inherit_output) {
            int nul = open("/dev/null", O_WRONLY);
            dup2(nul, 1);
            dup2(nul, 2);
        }
        std::vector<char*> argv;
        for (auto& a : args) argv.push_back(const_cast<char*>(a.c_str()));
        argv.push_back(nullptr);
        execvp(argv[0], argv.data());
        _exit(127);
    }
    impl_->pid = pid;
    return true;
}

bool ChildProcess::running() {
    if (!impl_ || impl_->reaped) return false;
    int status;
    pid_t r = waitpid(impl_->pid, &status, WNOHANG);
    if (r == impl_->pid) {
        impl_->reaped = true;
        impl_->status = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
        return false;
    }
    return r == 0;
}

void ChildProcess::kill() {
    if (running()) ::kill(-impl_->pid, SIGTERM);
}

int ChildProcess::wait() {
    if (!impl_) return -1;
    if (!impl_->reaped) {
        int status;
        waitpid(impl_->pid, &status, 0);
        impl_->reaped = true;
        impl_->status = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
    }
    return impl_->status;
}

ChildProcess::~ChildProcess() {
    if (!impl_) return;
    if (running()) {
        ::kill(-impl_->pid, SIGTERM);
        for (int i = 0; i < 20 && running(); i++) std::this_thread::sleep_for(std::chrono::milliseconds(50));
        if (running()) ::kill(-impl_->pid, SIGKILL);
        wait();
    }
}

#endif

ChildProcess::ChildProcess() = default;

std::string find_executable(const std::string& name, const std::string& self_dir) {
#ifdef _WIN32
    const std::string exe = name + ".exe";
    const char sep = '\\', path_sep = ';';
    auto exists = [](const std::string& p) { return GetFileAttributesA(p.c_str()) != INVALID_FILE_ATTRIBUTES; };
#else
    const std::string exe = name;
    const char sep = '/', path_sep = ':';
    auto exists = [](const std::string& p) { return access(p.c_str(), X_OK) == 0; };
#endif
    std::vector<std::string> dirs;
    if (!self_dir.empty()) {
        dirs.push_back(self_dir);
        dirs.push_back(self_dir + sep + "platform-tools");
    }
    for (const char* var : {"ANDROID_HOME", "ANDROID_SDK_ROOT"})
        if (const char* v = std::getenv(var)) dirs.push_back(std::string(v) + sep + "platform-tools");
#ifdef _WIN32
    if (const char* v = std::getenv("LOCALAPPDATA")) dirs.push_back(std::string(v) + "\\Android\\Sdk\\platform-tools");
#endif
    if (const char* path = std::getenv("PATH")) {
        std::string p(path);
        size_t start = 0;
        while (start <= p.size()) {
            size_t end = p.find(path_sep, start);
            if (end == std::string::npos) end = p.size();
            if (end > start) dirs.push_back(p.substr(start, end - start));
            start = end + 1;
        }
    }
    for (auto& d : dirs) {
        std::string candidate = d + sep + exe;
        if (exists(candidate)) return candidate;
    }
    return "";
}

}  // namespace dx
