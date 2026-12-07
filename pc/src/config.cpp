#include "config.h"

#include <cstdlib>
#include <fstream>
#include <sstream>
#include <sys/stat.h>

#ifdef _WIN32
#include <direct.h>
#endif

#include "net.h"

namespace dx {

namespace {

void make_dirs(const std::string& path) {
    for (size_t i = 1; i <= path.size(); i++) {
        if (i == path.size() || path[i] == '/' || path[i] == '\\') {
            std::string part = path.substr(0, i);
            if (part.empty() || (part.size() == 2 && part[1] == ':')) continue;
#ifdef _WIN32
            _mkdir(part.c_str());
#else
            mkdir(part.c_str(), 0700);
#endif
        }
    }
}

}  // namespace

std::string default_config_dir() {
#ifdef _WIN32
    const char* appdata = std::getenv("APPDATA");
    return std::string(appdata ? appdata : ".") + "\\Dexium";
#else
    const char* xdg = std::getenv("XDG_CONFIG_HOME");
    if (xdg && *xdg) return std::string(xdg) + "/dexium";
    const char* home = std::getenv("HOME");
    return std::string(home ? home : ".") + "/.config/dexium";
#endif
}

Config::Config(std::string dir) : dir_(dir.empty() ? default_config_dir() : std::move(dir)) {
#ifdef _WIN32
    path_ = dir_ + "\\dexium.conf";
#else
    path_ = dir_ + "/dexium.conf";
#endif
    load();
    if (pc_id_.size() != 16) {
        pc_id_ = random_bytes(16);
        save();
    }
}

std::string Config::pc_name() const {
    return name_override_.empty() ? net::host_name() : name_override_;
}

void Config::load() {
    std::ifstream f(path_);
    std::string line;
    while (std::getline(f, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        std::istringstream in(line);
        std::string key;
        in >> key;
        try {
            if (key == "pc_id") {
                std::string v;
                in >> v;
                pc_id_ = from_hex(v);
            } else if (key == "pc_name") {
                std::getline(in >> std::ws, name_override_);
            } else if (key == "phone") {
                std::string id, k, name;
                in >> id >> k;
                std::getline(in >> std::ws, name);
                PairedPhone p{from_hex(id), from_hex(k), name};
                if (p.id.size() == 16 && p.key.size() == 32) phones_.push_back(p);
            }
        } catch (const std::exception&) {
            // skip malformed lines
        }
    }
}

void Config::save() const {
    make_dirs(dir_);
    std::string tmp = path_ + ".tmp";
    {
        std::ofstream f(tmp, std::ios::trunc);
        f << "# Dexium PC configuration. Pairing keys are secrets: keep this file private.\n";
        f << "pc_id " << to_hex(pc_id_) << "\n";
        if (!name_override_.empty()) f << "pc_name " << name_override_ << "\n";
        for (auto& p : phones_) f << "phone " << to_hex(p.id) << " " << to_hex(p.key) << " " << p.name << "\n";
    }
#ifndef _WIN32
    chmod(tmp.c_str(), 0600);
#else
    std::remove(path_.c_str());
#endif
    std::rename(tmp.c_str(), path_.c_str());
}

bool Config::find_phone(const Bytes& id, PairedPhone& out) const {
    std::lock_guard<std::mutex> lock(mutex_);
    for (auto& p : phones_)
        if (p.id == id) {
            out = p;
            return true;
        }
    return false;
}

void Config::add_phone(const PairedPhone& phone) {
    std::lock_guard<std::mutex> lock(mutex_);
    for (auto& p : phones_)
        if (p.id == phone.id) {
            p = phone;
            save();
            return;
        }
    phones_.push_back(phone);
    save();
}

bool Config::remove_phone(const std::string& which) {
    std::lock_guard<std::mutex> lock(mutex_);
    for (auto it = phones_.begin(); it != phones_.end(); ++it)
        if (to_hex(it->id) == which || it->name == which) {
            phones_.erase(it);
            save();
            return true;
        }
    return false;
}

std::vector<PairedPhone> Config::phones() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return phones_;
}

}  // namespace dx
