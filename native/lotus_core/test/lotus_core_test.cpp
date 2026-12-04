// Teste minimo: versao, log grava e fecha.
#include "lotus_core.h"

#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>

int main() {
    if (std::strlen(lotus_version()) == 0) return 1;
    const auto path = std::filesystem::temp_directory_path() / "lotus_core_test.log";
    std::filesystem::remove(path);
    if (lotus_log_open(path.c_str()) != 0) return 2;
    lotus_log(LOTUS_LOG_INFO, "ola");
    lotus_log_close();
    lotus_log(LOTUS_LOG_INFO, "ignorado");  // sem log aberto: nao pode quebrar
    std::ifstream in(path);
    std::string line;
    std::getline(in, line);
    if (line.find("INFO  ola") == std::string::npos) return 3;
    std::puts("lotus_core_test ok");
    return 0;
}
