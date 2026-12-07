// lotus_interp: interpolacao RIFE com TensorRT, como plugin VapourSynth (API4).
//
//   lotus.RIFE(clip, onnx, multi_num, multi_den=1, streams=2, engine_dir, trt_dir, ab_flag, lean=1,
//              matrix=1, align=32)
//
// - clip YUV 4:2:0 (8 a 16 bits, faixa limitada): a conversao para RGB e o pad ate multiplo de "align"
//   acontecem na GPU (lotus_kernels.cu), e a saida volta no mesmo formato. matrix: 1 = BT.709,
//   5/6 = BT.601, 9 = BT.2020 (codigos do VapourSynth/H.273).
// - ou clip RGBH com largura/altura ja alinhadas (caminho antigo; usado pelo teste contra o vs-mlrt).
// - onnx no formato "v1" (11 canais: img0 RGB, img1 RGB, timestep, grade x, grade y, 2/(w-1), 2/(h-1)).
// - onnx so de fluxo (tools/export_onnx.py --flow-only, saida lotus_flow_mask): roda em meia resolucao e o warp final
//   acontece no kernel, direto no YUV em resolucao cheia (4K: 50 quadros/s contra 17 do modelo cheio).
//   So com clip YUV e align multiplo de 64.
// - O engine TensorRT e compilado uma vez por (modelo, resolucao, GPU, versao) e fica em engine_dir.
// - lean=1: engine "version compatible" executado pelo nvinfer_lean (35 MB) em vez do nvinfer completo
//   (358 MB); o completo so e carregado na primeira vez, para compilar.
// - ab_flag: nome de memoria compartilhada de 1 byte; 0 = devolve os quadros originais repetidos (A/B
//   instantaneo, sem chamar a GPU), 1 = interpola.
// - Quadro de origem com _SceneChangeNext = 1 nao e interpolado (repete), como no vs-mlrt.
// - scene_detect=1 (padrao, so YUV): o proprio plugin acha os cortes (ver IsCut) e repete o quadro neles.
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <memory>
#include <mutex>
#include <thread>
#include <chrono>
#include <numeric>
#include <string>
#include <vector>

#include <VapourSynth4.h>
#include <cuda.h>
#include <cuda_runtime_api.h>
#pragma warning(push)
#pragma warning(disable : 4100 4996)
#include <NvInfer.h>
#include <NvOnnxParser.h>
#pragma warning(pop)

#include "lotus_kernels_ptx.h"

using namespace nvinfer1;

namespace {

std::wstring Wide(const std::string& s)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), w.data(), n);
    return w;
}

std::string ReadFile(const std::wstring& path)
{
    std::ifstream f(path, std::ios::binary);
    return f ? std::string(std::istreambuf_iterator<char>(f), {}) : std::string();
}

bool WriteFileAtomic(const std::wstring& path, const void* data, size_t size)
{
    auto tmp = path + L".tmp";
    {
        std::ofstream f(tmp, std::ios::binary);
        if (!f.write(static_cast<const char*>(data), (std::streamsize)size)) return false;
    }
    return MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING) != 0;
}

uint64_t Fnv1a(const void* data, size_t size, uint64_t h = 1469598103934665603ull)
{
    auto p = static_cast<const uint8_t*>(data);
    for (size_t i = 0; i < size; i++) h = (h ^ p[i]) * 1099511628211ull;
    return h;
}

// float -> half (round to nearest even); so precisa de valores normais em [-1, 1]
uint16_t ToHalf(float f)
{
    uint32_t x;
    std::memcpy(&x, &f, 4);
    uint32_t sign = (x >> 16) & 0x8000;
    int e = int((x >> 23) & 0xff) - 127 + 15;
    uint32_t m = x & 0x7fffff;
    if (e <= 0) return (uint16_t)sign;  // subnormal: vira zero (so acontece perto de 0 na grade)
    uint32_t h = sign | (uint32_t(e) << 10) | (m >> 13);
    uint32_t rest = m & 0x1fff;
    if (rest > 0x1000 || (rest == 0x1000 && (h & 1))) h++;
    return (uint16_t)h;
}

struct Logger final : ILogger
{
    const VSAPI* vsapi = nullptr;
    VSCore* core = nullptr;
    void log(Severity s, const char* msg) noexcept override
    {
        if (s > Severity::kWARNING || !vsapi || !core) return;
        vsapi->logMessage(s <= Severity::kERROR ? mtWarning : mtInformation, (std::string("lotus_interp: ") + msg).c_str(), core);
    }
};

// DLLs do TensorRT carregadas sob demanda (GetProcAddress: sem import lib, e o nvinfer completo so entra
// no processo quando e preciso compilar um engine).
using CreateFn = void* (*)(void*, int32_t);
using ParserFn = void* (*)(void*, void*, int);

struct TrtDlls
{
    std::wstring dir;
    void* Proc(const wchar_t* dll, const char* name) const
    {
        HMODULE m = LoadLibraryExW((dir + L"\\" + dll).c_str(), nullptr,
                                   LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        return m ? reinterpret_cast<void*>(GetProcAddress(m, name)) : nullptr;
    }
};

struct Slot
{
    IExecutionContext* ctx = nullptr;
    cudaStream_t stream = nullptr;
    char* in = nullptr;
    char* out = nullptr;
    char* yuv = nullptr;  // caminho YUV: quadro de saida, Y+U+V contiguos
    float* gerr = nullptr;  // modo half: soma do erro dos warps (deteccao de corte), zerada a cada quadro
};

// Quadro de origem ja na GPU (caminho YUV). Cada quadro de origem serve a varios quadros de saida (24 -> 60 fps:
// ~1,5 por par) e a dois pares (como b de um e a do seguinte): subir de novo custa PCIe, que no 4K pesa ~20%.
struct Src
{
    int idx = -1;
    char* dev = nullptr;
    cudaEvent_t ready = nullptr;  // upload enfileirado e concluido na stream de quem subiu
    int refs = 0;
    bool loading = false;
    uint64_t used = 0;
};

// Quadro de origem resumido para achar cortes: luma reduzida (media de blocos, ~480 de largura) e o histograma
// de cada quadrante.
struct Thumb
{
    int idx = -1;
    std::vector<float> y;
    float mean = 0;
    float hist[4][32]{};
};

struct Interp
{
    bool sceneDetect = true;
    std::mutex thumbLock;
    std::vector<std::shared_ptr<const Thumb>> thumbs;  // anel dos ultimos quadros resumidos
    size_t thumbNext = 0;
    VSNode* node = nullptr;
    VSVideoInfo vi{};
    int srcFrames = 0, w = 0, h = 0;  // w/h: tamanho do modelo (com pad)
    std::atomic<int64_t> lastDurNum{0}, lastDurDen{0};  // duracao do ultimo quadro de saida
    bool yuv = false;
    bool half = false;  // modelo so de fluxo (tools/export_onnx.py --flow-only): roda em meia resolucao, warp final no kernel
    int vw = 0, vh = 0, bits = 8, bytes = 1;  // tamanho e amostra do video
    float kr = 0.2126f, kb = 0.0722f;
    CUmodule mod = nullptr;
    CUfunction toRgb = nullptr, toYuv = nullptr, warp = nullptr, warpErr = nullptr, barFix = nullptr;
    int64_t num = 2, den = 1;  // multiplicador num/den
    Logger log;
    IRuntime* runtime = nullptr;
    ICudaEngine* engine = nullptr;
    std::vector<Slot> slots;
    std::mutex m;
    std::condition_variable cv;
    std::vector<int> idle;
    std::vector<Src> cache;
    uint64_t tick = 0;
    std::vector<char*> pinFree;  // buffers pinned para a volta GPU -> CPU: a DMA roda a toda velocidade e a stream sai logo
    HANDLE abMap = nullptr;
    const volatile uint8_t* ab = nullptr;
    std::string key;  // identifica o que foi alocado no Init (ver TakeParked)

    ~Interp()
    {
        for (auto& s : slots)
        {
            if (s.stream) cudaStreamSynchronize(s.stream);
            delete s.ctx;
            cudaFree(s.in);
            cudaFree(s.out);
            cudaFree(s.yuv);
            cudaFree(s.gerr);
            if (s.stream) cudaStreamDestroy(s.stream);
        }
        for (auto& e : cache)
        {
            cudaFree(e.dev);
            if (e.ready) cudaEventDestroy(e.ready);
        }
        for (auto* p : pinFree) cudaFreeHost(p);
        delete engine;
        delete runtime;
        if (mod) cuModuleUnload(mod);
        if (ab) UnmapViewOfFile((LPCVOID)ab);
        if (abMap) CloseHandle(abMap);
    }

    size_t Plane() const { return (size_t)w * h * 2; }
    int Cw() const { return (vw + 1) / 2; }
    int Ch() const { return (vh + 1) / 2; }
    size_t YuvSize() const { return ((size_t)vw * vh + 2 * (size_t)Cw() * Ch()) * bytes; }

    void Upload(const VSFrame* f, char* dev, cudaStream_t st, const VSAPI* vsapi) const
    {
        size_t off = 0;
        for (int p = 0; p < 3; p++)
        {
            size_t row = size_t(p ? Cw() : vw) * bytes;
            int rows = p ? Ch() : vh;
            cudaMemcpy2DAsync(dev + off, row, vsapi->getReadPtr(f, p), vsapi->getStride(f, p), row, rows, cudaMemcpyHostToDevice, st);
            off += row * rows;
        }
    }

    CUresult ToRgb(const char* yuvDev, char* rgbDev, cudaStream_t st) const
    {
        CUdeviceptr Y = (CUdeviceptr)yuvDev, U = Y + (size_t)vw * vh * bytes, V = U + (size_t)Cw() * Ch() * bytes, dst = (CUdeviceptr)rgbDev;
        int sy = vw, suv = Cw(), ww = vw, hh = vh, b = bits, W = w, H = h;
        float r = kr, k = kb;
        void* args[] = {&Y, &U, &V, &sy, &suv, &ww, &hh, &b, &r, &k, &dst, &W, &H};
        return cuLaunchKernel(toRgb, (W + 15) / 16, (H + 15) / 16, 1, 16, 16, 1, 0, (CUstream)st, args, nullptr);
    }

    CUresult Warp(const char* aDev, const char* bDev, char* oDev, const char* flowDev, float* gerr, float t, cudaStream_t st) const
    {
        CUdeviceptr A = (CUdeviceptr)aDev, B = (CUdeviceptr)bDev, O = (CUdeviceptr)oDev, F = (CUdeviceptr)flowDev, G = (CUdeviceptr)gerr;
        int ww = vw, hh = vh, b = bits, W = w, H = h;
        cudaMemsetAsync(gerr, 0, sizeof(float), st);
        void* eargs[] = {&A, &B, &ww, &hh, &b, &F, &W, &H, &G};
        auto r = cuLaunchKernel(warpErr, (((vw + 3) / 4) + 15) / 16, (((vh + 3) / 4) + 15) / 16, 1, 16, 16, 1, 0, (CUstream)st, eargs, nullptr);
        if (r != CUDA_SUCCESS) return r;
        void* args[] = {&A, &B, &O, &ww, &hh, &b, &F, &W, &H, &G, &t};
        return cuLaunchKernel(warp, (Cw() + 15) / 16, (Ch() + 15) / 16, 1, 16, 16, 1, 0, (CUstream)st, args, nullptr);
    }

    CUresult ToYuv(const char* rgbDev, char* yuvDev, cudaStream_t st) const
    {
        CUdeviceptr src = (CUdeviceptr)rgbDev, Y = (CUdeviceptr)yuvDev, U = Y + (size_t)vw * vh * bytes, V = U + (size_t)Cw() * Ch() * bytes;
        int W = w, H = h, sy = vw, suv = Cw(), ww = vw, hh = vh, b = bits;
        float r = kr, k = kb;
        void* args[] = {&src, &W, &H, &Y, &U, &V, &sy, &suv, &ww, &hh, &b, &r, &k};
        return cuLaunchKernel(toYuv, (Cw() + 15) / 16, (Ch() + 15) / 16, 1, 16, 16, 1, 0, (CUstream)st, args, nullptr);
    }

    CUresult BarFix(const char* aDev, const char* bDev, char* oDev, float t, cudaStream_t st) const
    {
        CUdeviceptr A = (CUdeviceptr)aDev, B = (CUdeviceptr)bDev, O = (CUdeviceptr)oDev;
        int ww = vw, hh = vh, b = bits;
        void* args[] = {&A, &B, &O, &ww, &hh, &b, &t};
        return cuLaunchKernel(barFix, (vw + 127) / 128, 1, 1, 128, 1, 1, 0, (CUstream)st, args, nullptr);
    }

    // Devolve o quadro idx na GPU (sobe se ainda nao esta). Quem chama espera Src::ready na propria stream e solta com Release.
    Src* Acquire(int idx, const VSFrame* f, cudaStream_t st, const VSAPI* vsapi)
    {
        std::unique_lock lk(m);
        for (;;)
        {
            for (auto& e : cache)
                if (e.idx == idx)
                {
                    e.refs++;
                    e.used = ++tick;
                    cv.wait(lk, [&] { return !e.loading; });
                    return &e;
                }
            Src* v = nullptr;
            for (auto& e : cache)
                if (e.refs == 0 && (!v || e.used < v->used)) v = &e;
            if (!v)
            {
                cv.wait(lk);  // todos em uso: espera alguem soltar
                continue;
            }
            v->idx = idx;
            v->refs = 1;
            v->loading = true;
            v->used = ++tick;
            lk.unlock();
            Upload(f, v->dev, st, vsapi);
            cudaEventRecord(v->ready, st);
            lk.lock();
            v->loading = false;
            cv.notify_all();
            return v;
        }
    }

    void Release(Src* a, Src* b)
    {
        {
            std::lock_guard lk(m);
            a->refs--;
            b->refs--;
        }
        cv.notify_all();
    }

    char* TakePin()
    {
        {
            std::lock_guard lk(m);
            if (!pinFree.empty())
            {
                char* p = pinFree.back();
                pinFree.pop_back();
                return p;
            }
        }
        char* p = nullptr;
        return cudaHostAlloc((void**)&p, YuvSize(), cudaHostAllocDefault) == cudaSuccess ? p : nullptr;
    }

    void GivePin(char* p)
    {
        if (!p) return;
        std::lock_guard lk(m);
        pinFree.push_back(p);
    }

    // ia: indice do quadro a na origem (b = ia + 1)
    std::string Run(int ia, const VSFrame* a, const VSFrame* b, float t, VSFrame* dst, const VSAPI* vsapi)
    {
        int si;
        {
            std::unique_lock lk(m);
            cv.wait(lk, [&] { return !idle.empty(); });
            si = idle.back();
            idle.pop_back();
        }
        Slot& s = slots[si];
        size_t row = (size_t)w * 2, plane = Plane();
        // ponytail: o upload dos quadros novos ainda parte de memoria paginavel (so ~0,4 por quadro de saida);
        // buffer pinned tambem na ida se o PCIe voltar a pesar
        bool ok = true;
        Src *sa = nullptr, *sb = nullptr;
        if (yuv)
        {
            sa = Acquire(ia, a, s.stream, vsapi);
            sb = Acquire(ia + 1, b, s.stream, vsapi);
            cudaStreamWaitEvent(s.stream, sa->ready, 0);
            cudaStreamWaitEvent(s.stream, sb->ready, 0);
            ok = ToRgb(sa->dev, s.in, s.stream) == CUDA_SUCCESS && ToRgb(sb->dev, s.in + 3 * plane, s.stream) == CUDA_SUCCESS;  // toRgb e a de meia resolucao no modo half
        }
        else
            for (int c = 0; c < 3; c++)
            {
                cudaMemcpy2DAsync(s.in + c * plane, row, vsapi->getReadPtr(a, c), vsapi->getStride(a, c), row, h, cudaMemcpyHostToDevice, s.stream);
                cudaMemcpy2DAsync(s.in + (3 + c) * plane, row, vsapi->getReadPtr(b, c), vsapi->getStride(b, c), row, h, cudaMemcpyHostToDevice, s.stream);
            }
        cuMemsetD16Async((CUdeviceptr)(s.in + 6 * plane), ToHalf(t), (size_t)w * h, (CUstream)s.stream);
        ok = ok && s.ctx->enqueueV3(s.stream);
        char* pin = nullptr;
        if (yuv)
        {
            char* o = s.yuv;
            ok = ok && (half ? Warp(sa->dev, sb->dev, o, s.out, s.gerr, t, s.stream) : ToYuv(s.out, o, s.stream)) == CUDA_SUCCESS;
            ok = ok && BarFix(sa->dev, sb->dev, o, t, s.stream) == CUDA_SUCCESS;
            pin = TakePin();
            if (pin)
                cudaMemcpyAsync(pin, o, YuvSize(), cudaMemcpyDeviceToHost, s.stream);
            else  // sem memoria pinned: copia direto, devagar
            {
                size_t off = 0;
                for (int p = 0; p < 3; p++)
                {
                    size_t prow = size_t(p ? Cw() : vw) * bytes;
                    int rows = p ? Ch() : vh;
                    cudaMemcpy2DAsync(vsapi->getWritePtr(dst, p), vsapi->getStride(dst, p), o + off, prow, prow, rows, cudaMemcpyDeviceToHost, s.stream);
                    off += prow * rows;
                }
            }
        }
        else
            for (int c = 0; c < 3; c++)
                cudaMemcpy2DAsync(vsapi->getWritePtr(dst, c), vsapi->getStride(dst, c), s.out + c * plane, row, row, h, cudaMemcpyDeviceToHost, s.stream);
        cudaError_t e = cudaStreamSynchronize(s.stream);
        {
            std::lock_guard lk(m);
            idle.push_back(si);
        }
        cv.notify_all();
        if (yuv) Release(sa, sb);
        if (pin)  // a stream ja esta livre: a copia para o quadro do VapourSynth roda fora dela
        {
            size_t off = 0;
            for (int p = 0; p < 3; p++)
            {
                size_t prow = size_t(p ? Cw() : vw) * bytes;
                int rows = p ? Ch() : vh;
                uint8_t* d = vsapi->getWritePtr(dst, p);
                ptrdiff_t stride = vsapi->getStride(dst, p);
                if ((size_t)stride == prow) std::memcpy(d, pin + off, prow * rows);
                else
                    for (int y = 0; y < rows; y++) std::memcpy(d + y * stride, pin + off + y * prow, prow);
                off += prow * rows;
            }
            GivePin(pin);
        }
        if (!ok) return "enqueueV3 / kernel de cor falhou";
        if (e != cudaSuccess) return std::string("CUDA: ") + cudaGetErrorString(e);
        return {};
    }
};

std::shared_ptr<const Thumb> GetThumb(Interp& d, int idx, VSFrameContext* fc, const VSAPI* vsapi)
{
    {
        std::lock_guard lk(d.thumbLock);
        for (auto& t : d.thumbs)
            if (t && t->idx == idx) return t;
    }
    const VSFrame* f = vsapi->getFrameFilter(idx, d.node, fc);
    if (!f) return nullptr;
    int block = std::max(4, d.vw / 480), tw = d.vw / block, th = d.vh / block;
    auto t = std::make_shared<Thumb>();
    t->idx = idx;
    t->y.resize((size_t)tw * th);
    const uint8_t* src = vsapi->getReadPtr(f, 0);
    ptrdiff_t stride = vsapi->getStride(f, 0);
    float black = float(16 << (d.bits - 8)), range = float(219 << (d.bits - 8)) * block * block;
    int count[4]{};
    for (int ty = 0; ty < th; ty++)
        for (int tx = 0; tx < tw; tx++)
        {
            uint32_t sum = 0;
            for (int y = ty * block; y < (ty + 1) * block; y++)
            {
                const uint8_t* line = src + y * stride;
                if (d.bytes == 1)
                    for (int x = tx * block; x < (tx + 1) * block; x++) sum += line[x];
                else
                    for (int x = tx * block; x < (tx + 1) * block; x++) sum += reinterpret_cast<const uint16_t*>(line)[x];
            }
            float v = std::clamp((sum - black * block * block) / range, 0.f, 1.f);
            t->y[(size_t)ty * tw + tx] = v;
            t->mean += v;
            int q = (ty >= th / 2 ? 2 : 0) + (tx >= tw / 2 ? 1 : 0);
            t->hist[q][std::min(31, int(v * 32))] += 1;
            count[q]++;
        }
    t->mean /= std::max<size_t>(1, t->y.size());
    for (int q = 0; q < 4; q++)
        for (float& h : t->hist[q]) h /= std::max(1, count[q]);
    vsapi->freeFrame(f);
    std::lock_guard lk(d.thumbLock);
    if (d.thumbs.size() < 12) d.thumbs.push_back(t);
    else d.thumbs[d.thumbNext++ % 12] = t;
    return t;
}

// Corte entre os quadros i e i+1? A diferenca de um corte e um pico isolado em relacao aos pares vizinhos; movimento
// rapido mantem os vizinhos altos. Dois sinais: brilho (pega corte entre cenas escuras) e histograma por quadrante
// (pega corte no meio de acao, onde o brilho ja varia muito). Clarao (tiro, explosao) tambem conta: o brilho medio
// salta de um quadro para o outro, o fluxo nao tem o que seguir e o resultado era imagem dupla. Limiares conferidos a olho em episodios reais; errar
// para mais custa um quadro repetido, errar para menos derrete uma cena na outra.
bool IsCut(Interp& d, int i, VSFrameContext* fc, const VSAPI* vsapi)
{
    std::shared_ptr<const Thumb> t[4];
    for (int k = 0; k < 4; k++)
    {
        int idx = i - 1 + k;
        if (idx >= 0 && idx < d.srcFrames) t[k] = GetThumb(d, idx, fc, vsapi);
    }
    if (!t[1] || !t[2]) return false;
    auto dist = [](const Thumb& a, const Thumb& b)
    {
        double y = 0, h = 0;
        for (size_t p = 0; p < a.y.size(); p++) y += std::abs(a.y[p] - b.y[p]);
        for (int q = 0; q < 4; q++)
            for (int p = 0; p < 32; p++) h += std::abs(a.hist[q][p] - b.hist[q][p]);
        return std::pair<double, double>(y / a.y.size(), h / 8);  // histograma: 0 (igual) a 1 (nada em comum)
    };
    auto [y, h] = dist(*t[1], *t[2]);
    double ay = 0, ah = 0;
    for (int k : {0, 2})
        if (t[k] && t[k + 1])
        {
            auto [ny, nh] = dist(*t[k], *t[k + 1]);
            ay = std::max(ay, ny);
            ah = std::max(ah, nh);
        }
    bool flash = std::abs(t[1]->mean - t[2]->mean) > 0.06f;  // fade comum muda ~0,02 por quadro
    return flash || y > 0.14 || (y > 0.025 && y > 3 * ay) || (h > 0.15 && h > 2.2 * ah);
}

const VSFrame* VS_CC GetFrame(int n, int reason, void* instance, void** frameData, VSFrameContext* fc, VSCore* core, const VSAPI* vsapi)
{
    auto* d = static_cast<Interp*>(instance);
    int64_t pos = (int64_t)n * d->den;
    int i = int(pos / d->num);
    int64_t rem = pos % d->num;

    if (reason == arInitial)
    {
        bool on = !d->ab || *d->ab;
        bool interp = rem && on && i + 1 < d->srcFrames;
        *frameData = reinterpret_cast<void*>(intptr_t(interp));  // a decisao vale ate o arAllFramesReady
        vsapi->requestFrameFilter(i, d->node, fc);
        if (interp) vsapi->requestFrameFilter(i + 1, d->node, fc);
        if (interp && d->sceneDetect && d->yuv)  // vizinhos do par, para a deteccao de corte
        {
            if (i > 0) vsapi->requestFrameFilter(i - 1, d->node, fc);
            if (i + 2 < d->srcFrames) vsapi->requestFrameFilter(i + 2, d->node, fc);
        }
        return nullptr;
    }
    if (reason != arAllFramesReady) return nullptr;

    bool requested = *frameData != nullptr;
    const VSFrame* a = vsapi->getFrameFilter(i, d->node, fc);
    bool interp = requested;
    if (interp)
    {
        int err = 0;
        if (vsapi->mapGetInt(vsapi->getFramePropertiesRO(a), "_SceneChangeNext", 0, &err) && !err) interp = false;
        if (interp && d->sceneDetect && d->yuv && IsCut(*d, i, fc, vsapi)) interp = false;
    }

    VSFrame* dst;
    if (!interp) dst = vsapi->copyFrame(a, core);
    else
    {
        const VSFrame* b = vsapi->getFrameFilter(i + 1, d->node, fc);
        dst = vsapi->newVideoFrame(&d->vi.format, d->vi.width, d->vi.height, a, core);
        auto err = d->Run(i, a, b, float(rem) / float(d->num), dst, vsapi);
        vsapi->freeFrame(b);
        if (!err.empty())
        {
            vsapi->freeFrame(a);
            vsapi->freeFrame(dst);
            vsapi->setFilterError(("lotus.RIFE: " + err).c_str(), fc);
            return nullptr;
        }
    }
    vsapi->freeFrame(a);
    // duracao do quadro de origem dividida pelo multiplicador (dst herdou as propriedades dele): o relogio do video segue o do
    // arquivo mesmo com fps variavel (celular, gravacao de tela). Um fps fixo tirava essas gravacoes de sincronia com o audio
    VSMap* p = vsapi->getFramePropertiesRW(dst);
    int e1 = 0, e2 = 0;
    int64_t dn = vsapi->mapGetInt(p, "_DurationNum", 0, &e1), dd = vsapi->mapGetInt(p, "_DurationDen", 0, &e2);
    if (!e1 && !e2 && dn > 0 && dd > 0)
    {
        dn *= d->den, dd *= d->num;
        d->lastDurNum = dn, d->lastDurDen = dd;
    }
    else  // o ultimo quadro do arquivo vem sem duracao: repete a anterior (sem ela o mpv fica sem relogio)
    {
        dn = d->lastDurDen ? d->lastDurNum.load() : d->vi.fpsDen;
        dd = d->lastDurDen ? d->lastDurDen.load() : d->vi.fpsNum;
    }
    if (dn > 0 && dd > 0)
    {
        int64_t k = std::gcd(dn, dd);
        vsapi->mapSetInt(p, "_DurationNum", dn / k, maReplace);
        vsapi->mapSetInt(p, "_DurationDen", dd / k, maReplace);
    }
    return dst;
}

// O mpv destroi e recria o script VapourSynth a cada seek (vf_vapoursynth: reset -> destroy_vs). Reabrir o engine
// (ler o ONNX, desserializar o plano, alocar VRAM) custava ~1 s por pulo. Entao o Free nao destroi: estaciona o Interp
// pronto, e o proximo Create com a mesma chave o pega de volta. So um fica estacionado, e some se ninguem o pedir.
std::mutex g_parkMu;
Interp* g_parked = nullptr;  // vazado de proposito: sem destrutor no fim do processo, com o CUDA ja derrubado
uint64_t g_parkGen = 0;

std::unique_ptr<Interp> TakeParked(const std::string& key)
{
    std::lock_guard lk(g_parkMu);
    if (!g_parked || g_parked->key != key) return nullptr;
    g_parkGen++;
    std::unique_ptr<Interp> p(g_parked);
    g_parked = nullptr;
    return p;
}

void VS_CC Free(void* instance, VSCore*, const VSAPI* vsapi)
{
    std::unique_ptr<Interp> d(static_cast<Interp*>(instance));
    vsapi->freeNode(d->node);
    d->node = nullptr;
    if (d->ab) UnmapViewOfFile((LPCVOID)d->ab);
    if (d->abMap) CloseHandle(d->abMap);
    d->ab = nullptr;
    d->abMap = nullptr;
    d->log.vsapi = nullptr;
    d->log.core = nullptr;
    for (auto& s : d->slots)
        if (s.stream) cudaStreamSynchronize(s.stream);

    std::unique_ptr<Interp> old;
    uint64_t gen;
    {
        std::lock_guard lk(g_parkMu);
        old.reset(g_parked);
        g_parked = d.release();
        gen = ++g_parkGen;
    }
    old.reset();  // a chave era outra: libera a VRAM dele
    std::thread([gen] {
        std::this_thread::sleep_for(std::chrono::seconds(45));
        std::unique_ptr<Interp> stale;
        std::lock_guard lk(g_parkMu);
        if (g_parked && g_parkGen == gen) { stale.reset(g_parked); g_parked = nullptr; }
    }).detach();
}

// Compila o engine a partir do ONNX (minutos, so na primeira vez por resolucao/GPU).
std::string BuildEngine(const TrtDlls& dlls, Logger& log, const std::string& onnx, int w, int h, bool lean, std::string& plan)
{
    auto createBuilder = reinterpret_cast<CreateFn>(dlls.Proc(L"nvinfer_10.dll", "createInferBuilder_INTERNAL"));
    auto createParser = reinterpret_cast<ParserFn>(dlls.Proc(L"nvonnxparser_10.dll", "createNvOnnxParser_INTERNAL"));
    if (!createBuilder || !createParser) return "nvinfer_10.dll / nvonnxparser_10.dll nao encontrados";

    std::unique_ptr<IBuilder> builder(static_cast<IBuilder*>(createBuilder(&log, NV_TENSORRT_VERSION)));
    if (!builder) return "createInferBuilder falhou";
    std::unique_ptr<INetworkDefinition> net(builder->createNetworkV2(0));
    std::unique_ptr<nvonnxparser::IParser> parser(static_cast<nvonnxparser::IParser*>(createParser(net.get(), &log, NV_ONNX_PARSER_VERSION)));
    if (!parser->parse(onnx.data(), onnx.size())) return "ONNX invalido";
    if (net->getNbInputs() != 1 || net->getNbOutputs() != 1) return "ONNX precisa de 1 entrada e 1 saida";

    ITensor* in = net->getInput(0);
    in->setType(DataType::kHALF);
    net->getOutput(0)->setType(DataType::kHALF);
    Dims d = in->getDimensions();
    if (d.nbDims != 4 || (d.d[1] != 11 && d.d[1] != -1)) return "ONNX nao e um RIFE v1 (11 canais)";

    std::unique_ptr<IBuilderConfig> cfg(builder->createBuilderConfig());
#pragma warning(suppress : 4996)
    cfg->setFlag(BuilderFlag::kFP16);
    // FP16 so nas convolucoes. Com tudo em FP16 (warp, somas do fluxo, resize) a saida enchia de manchas que o modelo nao tem
    // (medido em 2026-12-07 contra o PyTorch em float32: ate 10% dos pixels errados; assim, 0,4%). Custa ~9% de velocidade.
    for (int i = 0; i < net->getNbLayers(); i++)
    {
        ILayer* layer = net->getLayer(i);
        auto type = layer->getType();
        if (type == LayerType::kCONVOLUTION || type == LayerType::kDECONVOLUTION || type == LayerType::kCONSTANT ||
            type == LayerType::kSHAPE)
            continue;
        auto out = layer->getOutput(0)->getType();
        if (out != DataType::kFLOAT && out != DataType::kHALF) continue;  // indices e formas ficam inteiros
        layer->setPrecision(DataType::kFLOAT);
        for (int o = 0; o < layer->getNbOutputs(); o++)
            if (layer->getOutput(o) != net->getOutput(0)) layer->setOutputType(o, DataType::kFLOAT);
    }
    if (lean)
    {
        cfg->setFlag(BuilderFlag::kVERSION_COMPATIBLE);
        cfg->setFlag(BuilderFlag::kEXCLUDE_LEAN_RUNTIME);
    }
    if (d.d[0] < 0 || d.d[2] < 0 || d.d[3] < 0)
    {
        auto* prof = builder->createOptimizationProfile();
        Dims4 shape{1, 11, h, w};
        for (auto sel : {OptProfileSelector::kMIN, OptProfileSelector::kOPT, OptProfileSelector::kMAX})
            prof->setDimensions(in->getName(), sel, shape);
        cfg->addOptimizationProfile(prof);
    }
    std::unique_ptr<IHostMemory> mem(builder->buildSerializedNetwork(*net, *cfg));
    if (!mem) return "falha ao compilar o engine TensorRT";
    plan.assign(static_cast<const char*>(mem->data()), mem->size());
    return {};
}

std::string Init(Interp& d, const std::string& onnxPath, const std::wstring& engineDir, const TrtDlls& dlls, int streams, bool lean)
{
    auto onnx = ReadFile(Wide(onnxPath));
    if (onnx.empty()) return "nao consegui ler " + onnxPath;

    // modelo so de fluxo: a saida se chama lotus_flow_mask (o nome esta em texto no protobuf)
    if (onnx.find("lotus_flow_mask") != std::string::npos)
    {
        if (!d.yuv) return "modelo de meia escala precisa de clip YUV 4:2:0";
        if (d.w % 64 || d.h % 64) return "modelo de meia escala precisa de align multiplo de 64";
        d.half = true;
        d.w /= 2;
        d.h /= 2;
    }

    cudaDeviceProp prop{};
    if (cudaGetDeviceProperties(&prop, 0) != cudaSuccess) return "nenhuma GPU NVIDIA com CUDA";
    if (d.yuv)
    {
        cudaFree(nullptr);  // cria o contexto primario, que a API do driver usa abaixo
        std::string sfx = d.bytes == 1 ? "_u8" : "_u16";
        if (cuModuleLoadData(&d.mod, kLotusPtx) != CUDA_SUCCESS ||
            cuModuleGetFunction(&d.toRgb, d.mod, ((d.half ? "yuv2rgb_half" : "yuv2rgb") + sfx).c_str()) != CUDA_SUCCESS ||
            cuModuleGetFunction(&d.toYuv, d.mod, ("rgb2yuv" + sfx).c_str()) != CUDA_SUCCESS ||
            cuModuleGetFunction(&d.warp, d.mod, ("warp" + sfx).c_str()) != CUDA_SUCCESS ||
            cuModuleGetFunction(&d.warpErr, d.mod, ("warp_err" + sfx).c_str()) != CUDA_SUCCESS ||
            cuModuleGetFunction(&d.barFix, d.mod, ("bar_fix" + sfx).c_str()) != CUDA_SUCCESS)
            return "kernels de cor nao carregaram (driver antigo?)";
    }

    // chave do cache: modelo + resolucao + modo + versao do TensorRT + GPU
    auto meta = std::to_string(d.w) + "x" + std::to_string(d.h) + (lean ? "|lean" : "|full") + "|" +
                std::to_string(NV_TENSORRT_VERSION) + "|fp16conv|" + prop.name + "|" + std::to_string(prop.major) + "." + std::to_string(prop.minor);
    auto key = Fnv1a(meta.data(), meta.size(), Fnv1a(onnx.data(), onnx.size()));
    wchar_t name[40];
    swprintf_s(name, L"\\rife_%016llx.plan", (unsigned long long)key);
    CreateDirectoryW(engineDir.c_str(), nullptr);
    auto cache = engineDir + name;

    auto plan = ReadFile(cache);
    if (plan.empty())
    {
        auto err = BuildEngine(dlls, d.log, onnx, d.w, d.h, lean, plan);
        if (!err.empty()) return err;
        WriteFileAtomic(cache, plan.data(), plan.size());
    }

    auto createRuntime = reinterpret_cast<CreateFn>(dlls.Proc(lean ? L"nvinfer_lean_10.dll" : L"nvinfer_10.dll", "createInferRuntime_INTERNAL"));
    if (!createRuntime) return "runtime TensorRT nao encontrado";
    d.runtime = static_cast<IRuntime*>(createRuntime(&d.log, NV_TENSORRT_VERSION));
    if (!d.runtime) return "createInferRuntime falhou";
    d.engine = d.runtime->deserializeCudaEngine(plan.data(), plan.size());
    if (!d.engine)
    {
        DeleteFileW(cache.c_str());  // engine de outra versao/driver: recompila na proxima
        return "engine em cache invalido (apagado; tente de novo)";
    }
    std::error_code ec;  // em uso: o app apaga os engines parados ha 30 dias
    std::filesystem::last_write_time(cache, std::filesystem::file_time_type::clock::now(), ec);

    const char* inName = d.engine->getIOTensorName(0);
    const char* outName = d.engine->getIOTensorName(1);
    if (d.engine->getTensorIOMode(inName) != TensorIOMode::kINPUT) std::swap(inName, outName);

    // grade e multiplicadores sao constantes: sobem uma vez por slot
    size_t px = (size_t)d.w * d.h, plane = d.Plane();
    std::vector<uint16_t> grid(4 * px);
    for (int y = 0; y < d.h; y++)
        for (int x = 0; x < d.w; x++)
        {
            size_t i = (size_t)y * d.w + x;
            grid[i] = ToHalf(2.0f * x / (d.w - 1) - 1);
            grid[px + i] = ToHalf(2.0f * y / (d.h - 1) - 1);
            grid[2 * px + i] = ToHalf(2.0f / (d.w - 1));
            grid[3 * px + i] = ToHalf(2.0f / (d.h - 1));
        }

    d.slots.resize(streams);
    for (int i = 0; i < streams; i++)
    {
        Slot& s = d.slots[i];
        s.ctx = d.engine->createExecutionContext();
        if (!s.ctx) return "createExecutionContext falhou (VRAM?)";
        if (cudaStreamCreateWithFlags(&s.stream, cudaStreamNonBlocking) != cudaSuccess ||
            cudaMalloc((void**)&s.in, 11 * plane) != cudaSuccess || cudaMalloc((void**)&s.out, (d.half ? 5 : 3) * plane) != cudaSuccess ||
            (d.yuv && cudaMalloc((void**)&s.yuv, d.YuvSize()) != cudaSuccess) || cudaMalloc((void**)&s.gerr, sizeof(float)) != cudaSuccess)
            return "sem VRAM para os buffers";
        cudaMemcpy(s.in + 7 * plane, grid.data(), 4 * plane, cudaMemcpyHostToDevice);
        s.ctx->setInputShape(inName, Dims4{1, 11, d.h, d.w});
        s.ctx->setTensorAddress(inName, s.in);
        s.ctx->setTensorAddress(outName, s.out);
        d.idle.push_back(i);
    }
    if (d.yuv)
    {
        d.cache.resize(2 * (size_t)streams + 4);  // cada Run segura 2; sobra para os que acabaram de sair
        for (auto& e : d.cache)
            if (cudaMalloc((void**)&e.dev, d.YuvSize()) != cudaSuccess || cudaEventCreateWithFlags(&e.ready, cudaEventDisableTiming) != cudaSuccess)
                return "sem VRAM para o cache de quadros";
    }
    return {};
}

void VS_CC Create(const VSMap* in, VSMap* out, void*, VSCore* core, const VSAPI* vsapi)
{
    auto d = std::make_unique<Interp>();
    d->log.vsapi = vsapi;
    d->log.core = core;
    int err = 0;
    d->node = vsapi->mapGetNode(in, "clip", 0, nullptr);
    auto fail = [&](const std::string& msg) {
        vsapi->mapSetError(out, ("lotus.RIFE: " + msg).c_str());
        vsapi->freeNode(d->node);
        d->node = nullptr;
    };

    const VSVideoInfo* vi = vsapi->getVideoInfo(d->node);
    const auto& fmt = vi->format;
    d->yuv = fmt.colorFamily == cfYUV && fmt.sampleType == stInteger && fmt.subSamplingW == 1 && fmt.subSamplingH == 1;
    bool rgbh = fmt.colorFamily == cfRGB && fmt.sampleType == stFloat && fmt.bitsPerSample == 16;
    if (!d->yuv && !rgbh) return fail("o clip precisa ser YUV 4:2:0 (8 a 16 bits) ou RGBH");
    if (vi->width <= 0 || vi->height <= 0) return fail("o clip precisa ter tamanho fixo");
    d->vw = vi->width;
    d->vh = vi->height;
    d->bits = fmt.bitsPerSample;
    d->bytes = fmt.bytesPerSample;
    int align = vsapi->mapGetIntSaturated(in, "align", 0, &err);
    if (err || align < 1) align = 32;
    if (rgbh && (vi->width % 32 || vi->height % 32)) return fail("RGBH: largura/altura precisam ser multiplas de 32 (faca o pad antes)");
    d->w = d->yuv ? (vi->width + align - 1) / align * align : vi->width;
    d->h = d->yuv ? (vi->height + align - 1) / align * align : vi->height;
    switch (vsapi->mapGetIntSaturated(in, "matrix", 0, &err))
    {
    case 5:
    case 6: d->kr = 0.299f, d->kb = 0.114f; break;
    case 9: d->kr = 0.2627f, d->kb = 0.0593f; break;
    default: break;  // 1 / ausente: BT.709
    }
    d->srcFrames = vi->numFrames;

    d->num = vsapi->mapGetInt(in, "multi_num", 0, nullptr);
    d->den = vsapi->mapGetInt(in, "multi_den", 0, &err);
    if (err) d->den = 1;
    if (d->den < 1 || d->num <= d->den) return fail("multi_num/multi_den precisa ser > 1");
    auto g = std::gcd(d->num, d->den);
    d->num /= g;
    d->den /= g;

    int streams = vsapi->mapGetIntSaturated(in, "streams", 0, &err);
    if (err) streams = 2;
    streams = std::clamp(streams, 1, 8);
    int lean = vsapi->mapGetIntSaturated(in, "lean", 0, &err);
    if (err) lean = 1;

    std::wstring engineDir;
    if (auto p = vsapi->mapGetData(in, "engine_dir", 0, &err); !err) engineDir = Wide(p);
    else
    {
        wchar_t buf[MAX_PATH];
        GetEnvironmentVariableW(L"LOCALAPPDATA", buf, MAX_PATH);
        engineDir = std::wstring(buf) + L"\\Lotus";
        CreateDirectoryW(engineDir.c_str(), nullptr);
        engineDir += L"\\engines";
    }

    TrtDlls dlls;
    if (auto p = vsapi->mapGetData(in, "trt_dir", 0, &err); !err) dlls.dir = Wide(p);
    else
    {
        wchar_t buf[MAX_PATH]{};
        HMODULE self = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&Create, &self);
        GetModuleFileNameW(self, buf, MAX_PATH);
        dlls.dir = buf;
        dlls.dir.resize(dlls.dir.find_last_of(L'\\'));
    }

    // o nvinfer carrega os nvinfer_builder_resource_*.dll pelo nome: a pasta precisa estar no PATH
    {
        wchar_t path[32767];
        DWORD n = GetEnvironmentVariableW(L"PATH", path, 32767);
        std::wstring cur(path, n);
        if (cur.find(dlls.dir) == std::wstring::npos) SetEnvironmentVariableW(L"PATH", (dlls.dir + L";" + cur).c_str());
    }

    if (auto name = vsapi->mapGetData(in, "ab_flag", 0, &err); !err)
    {
        d->abMap = OpenFileMappingW(FILE_MAP_READ, FALSE, Wide(name).c_str());
        if (d->abMap) d->ab = static_cast<const volatile uint8_t*>(MapViewOfFile(d->abMap, FILE_MAP_READ, 0, 0, 1));
    }

    // mesmo modelo, tamanho e formato do Interp estacionado pelo Free (seek do mpv): reaproveita engine e buffers
    std::string onnxPath = vsapi->mapGetData(in, "onnx", 0, nullptr);
    WIN32_FILE_ATTRIBUTE_DATA fa{};
    GetFileAttributesExW(Wide(onnxPath).c_str(), GetFileExInfoStandard, &fa);
    d->key = onnxPath + "|" + std::to_string(fa.ftLastWriteTime.dwLowDateTime) + "|" + std::to_string(fa.nFileSizeLow) + "|" +
             std::to_string(d->w) + "x" + std::to_string(d->h) + "|" + std::to_string(d->vw) + "x" + std::to_string(d->vh) + "|" +
             std::to_string(d->bits) + "|" + (d->yuv ? "yuv" : "rgb") + "|" + std::to_string(streams) + "|" + std::to_string(lean);
    if (auto old = TakeParked(d->key))
    {
        old->node = d->node;
        old->ab = d->ab;
        old->abMap = d->abMap;
        old->kr = d->kr;
        old->kb = d->kb;
        old->num = d->num;
        old->den = d->den;
        old->srcFrames = d->srcFrames;
        old->log.vsapi = vsapi;
        old->log.core = core;
        old->tick = 0;
        old->idle.clear();
        for (int i = 0; i < (int)old->slots.size(); i++) old->idle.push_back(i);
        for (auto& e : old->cache) { e.idx = -1; e.refs = 0; e.loading = false; e.used = 0; }
        d->node = nullptr;
        d->ab = nullptr;
        d->abMap = nullptr;
        d = std::move(old);
    }
    else if (auto e = Init(*d, onnxPath, engineDir, dlls, streams, lean != 0); !e.empty())
        return fail(e);

    int scene = vsapi->mapGetIntSaturated(in, "scene_detect", 0, &err);
    d->sceneDetect = err || scene != 0;
    d->thumbs.clear();  // os indices de quadro recomecam a cada seek (Interp reaproveitado)
    d->thumbNext = 0;

    d->vi = *vi;
    d->vi.numFrames = (int)std::min<int64_t>((int64_t)vi->numFrames * d->num / d->den, INT32_MAX);
    if (vi->fpsNum > 0 && vi->fpsDen > 0)
    {
        int64_t fn = vi->fpsNum * d->num, fd = vi->fpsDen * d->den, k = std::gcd(fn, fd);
        d->vi.fpsNum = fn / k;
        d->vi.fpsDen = fd / k;
    }

    VSFilterDependency dep{d->node, rpGeneral};
    vsapi->createVideoFilter(out, "RIFE", &d->vi, GetFrame, Free, fmParallel, &dep, 1, d.get(), core);
    d.release();
}

}  // namespace

VS_EXTERNAL_API(void) VapourSynthPluginInit2(VSPlugin* plugin, const VSPLUGINAPI* vspapi)
{
    // o mpv recria o script a cada seek e o VS descarrega a DLL junto: sem isso o Interp estacionado (g_parked) morreria
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&VapourSynthPluginInit2, &self);
    vspapi->configPlugin("com.lotus.interp", "lotus", "Lotus RIFE (TensorRT)", VS_MAKE_VERSION(1, 0), VAPOURSYNTH_API_VERSION, 0, plugin);
    vspapi->registerFunction("RIFE",
                             "clip:vnode;onnx:data;multi_num:int;multi_den:int:opt;streams:int:opt;"
                             "engine_dir:data:opt;trt_dir:data:opt;ab_flag:data:opt;lean:int:opt;matrix:int:opt;align:int:opt;scene_detect:int:opt;",
                             "clip:vnode;", Create, nullptr, plugin);
}
