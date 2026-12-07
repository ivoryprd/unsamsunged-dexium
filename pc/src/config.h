// Persistent PC identity and paired phones, stored in a small text file:
//   Windows: %APPDATA%\Dexium\dexium.conf    others: $XDG_CONFIG_HOME/dexium/dexium.conf (~/.config/...)
#pragma once

#include <mutex>
#include <string>
#include <vector>

#include "crypto.h"

namespace dx {

struct PairedPhone {
    Bytes id;   // 16 bytes
    Bytes key;  // 32-byte pairing key
    std::string name;
};

class Config {
public:
    // Loads (or creates) the config in `dir`; empty dir = platform default.
    explicit Config(std::string dir = "");

    const Bytes& pc_id() const { return pc_id_; }
    const std::string& dir() const { return dir_; }
    std::string pc_name() const;

    bool find_phone(const Bytes& id, PairedPhone& out) const;
    void add_phone(const PairedPhone& p);  // replaces an existing entry; saves
    bool remove_phone(const std::string& id_hex_or_name);  // saves
    std::vector<PairedPhone> phones() const;

private:
    void load();
    void save() const;
    std::string dir_, path_;
    Bytes pc_id_;
    std::string name_override_;
    std::vector<PairedPhone> phones_;
    mutable std::mutex mutex_;
};

std::string default_config_dir();

}  // namespace dx
