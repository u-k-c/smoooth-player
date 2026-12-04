// Conversao de cor na GPU para o lotus_interp: YUV 4:2:0 (8 ou 10/16 bits, faixa limitada) <-> RGB meia
// precisao planar no tamanho do modelo (com o pad zerado). Assim a CPU nao converte nada e o PCIe leva
// YUV (1,5 amostra por pixel) em vez de RGBH (3 amostras).
//
// Compilado para PTX por tools/build_kernels.ps1; o driver compila o PTX para a GPU ao carregar.
// Croma: amostra a esquerda na horizontal e centrada na vertical (MPEG-2/H.264/HEVC).
#include <cuda_fp16.h>
#include <stdint.h>

template <typename T>
__device__ void YuvToRgb(const T* Y, const T* U, const T* V, int sy, int suv, int w, int h, int bits,
                         float kr, float kb, __half* dst, int W, int H)
{
    int x = blockIdx.x * blockDim.x + threadIdx.x, y = blockIdx.y * blockDim.y + threadIdx.y;
    if (x >= W || y >= H) return;
    size_t i = (size_t)y * W + x, plane = (size_t)W * H;
    if (x >= w || y >= h)
    {
        dst[i] = dst[plane + i] = dst[2 * plane + i] = __float2half(0.f);
        return;
    }
    float s = (float)(1 << (bits - 8));
    float yy = ((float)Y[(size_t)y * sy + x] - 16.f * s) / (219.f * s);

    int cw = (w + 1) / 2, ch = (h + 1) / 2;
    float fx = x * 0.5f, fy = fmaxf((y - 0.5f) * 0.5f, 0.f);
    int x0 = (int)fx, y0 = (int)fy;
    float ax = fx - x0, ay = fy - y0;
    int x1 = min(x0 + 1, cw - 1), y1 = min(y0 + 1, ch - 1);
    auto smp = [&](const T* P) {
        float a = P[(size_t)y0 * suv + x0], b = P[(size_t)y0 * suv + x1];
        float c = P[(size_t)y1 * suv + x0], d = P[(size_t)y1 * suv + x1];
        return (a * (1 - ax) + b * ax) * (1 - ay) + (c * (1 - ax) + d * ax) * ay;
    };
    float cb = (smp(U) - 128.f * s) / (224.f * s), cr = (smp(V) - 128.f * s) / (224.f * s);
    float r = yy + 2.f * (1.f - kr) * cr, b = yy + 2.f * (1.f - kb) * cb;
    float g = (yy - kr * r - kb * b) / (1.f - kr - kb);
    dst[i] = __float2half(r);
    dst[plane + i] = __float2half(g);
    dst[2 * plane + i] = __float2half(b);
}

// uma thread por amostra de croma: escreve os 2x2 Y dela e o Cb/Cr ([1 2 1]/4 na horizontal, media na vertical)
template <typename T>
__device__ void RgbToYuv(const __half* src, int W, int H, T* Y, T* U, T* V, int sy, int suv, int w, int h,
                         int bits, float kr, float kb)
{
    int i = blockIdx.x * blockDim.x + threadIdx.x, j = blockIdx.y * blockDim.y + threadIdx.y;
    if (i >= (w + 1) / 2 || j >= (h + 1) / 2) return;
    float s = (float)(1 << (bits - 8)), maxv = (float)((1 << bits) - 1), kg = 1.f - kr - kb;
    size_t plane = (size_t)W * H;
    float cbs = 0.f, crs = 0.f, wsum = 0.f;
    for (int dy = 0; dy < 2; dy++)
    {
        int y = min(2 * j + dy, h - 1);
        for (int dx = -1; dx <= 1; dx++)
        {
            int x = min(max(2 * i + dx, 0), w - 1);
            size_t k = (size_t)y * W + x;
            float r = __half2float(src[k]), g = __half2float(src[plane + k]), b = __half2float(src[2 * plane + k]);
            float yy = kr * r + kg * g + kb * b;
            if (dx >= 0 && 2 * i + dx < w && 2 * j + dy < h)
                Y[(size_t)(2 * j + dy) * sy + 2 * i + dx] = (T)fminf(fmaxf(rintf(yy * 219.f * s + 16.f * s), 0.f), maxv);
            float wt = dx == 0 ? 0.5f : 0.25f;
            cbs += wt * (b - yy) / (2.f * (1.f - kb));
            crs += wt * (r - yy) / (2.f * (1.f - kr));
            wsum += wt;
        }
    }
    U[(size_t)j * suv + i] = (T)fminf(fmaxf(rintf(cbs / wsum * 224.f * s + 128.f * s), 0.f), maxv);
    V[(size_t)j * suv + i] = (T)fminf(fmaxf(rintf(crs / wsum * 224.f * s + 128.f * s), 0.f), maxv);
}

extern "C" {
__global__ void yuv2rgb_u8(const uint8_t* Y, const uint8_t* U, const uint8_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb, __half* dst, int W, int H)
{
    YuvToRgb(Y, U, V, sy, suv, w, h, bits, kr, kb, dst, W, H);
}
__global__ void yuv2rgb_u16(const uint16_t* Y, const uint16_t* U, const uint16_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb, __half* dst, int W, int H)
{
    YuvToRgb(Y, U, V, sy, suv, w, h, bits, kr, kb, dst, W, H);
}
__global__ void rgb2yuv_u8(const __half* src, int W, int H, uint8_t* Y, uint8_t* U, uint8_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb)
{
    RgbToYuv(src, W, H, Y, U, V, sy, suv, w, h, bits, kr, kb);
}
__global__ void rgb2yuv_u16(const __half* src, int W, int H, uint16_t* Y, uint16_t* U, uint16_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb)
{
    RgbToYuv(src, W, H, Y, U, V, sy, suv, w, h, bits, kr, kb);
}
}
