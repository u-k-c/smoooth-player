// lotus_core: nucleo nativo do player. Fase 1: versao e log.
// API C pura (estavel para P/Invoke); strings em UTF-8, caminhos em UTF-16.
#pragma once
#include <stdint.h>

#ifdef LOTUS_BUILD
#define LOTUS_API extern "C" __declspec(dllexport)
#else
#define LOTUS_API extern "C" __declspec(dllimport)
#endif

enum lotus_log_level { LOTUS_LOG_DEBUG = 0, LOTUS_LOG_INFO = 1, LOTUS_LOG_WARN = 2, LOTUS_LOG_ERROR = 3 };

// Versao da DLL, ex.: "0.1.0". Ponteiro estatico, nao liberar.
LOTUS_API const char* lotus_version(void);

// Abre (ou cria) o arquivo de log, em modo append. Retorna 0 se deu certo.
LOTUS_API int lotus_log_open(const wchar_t* path);

// Escreve uma linha com data/hora, nivel e mensagem. Thread-safe. Sem log aberto, nao faz nada.
LOTUS_API void lotus_log(int level, const char* message);

LOTUS_API void lotus_log_close(void);
