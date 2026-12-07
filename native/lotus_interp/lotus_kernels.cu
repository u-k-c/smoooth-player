// Conversao de cor na GPU para o lotus_interp: YUV 4:2:0 (8 ou 10/16 bits, faixa limitada) <-> RGB meia
// precisao planar no tamanho do modelo (com o pad zerado). Assim a CPU nao converte nada e o PCIe leva
// YUV (1,5 amostra por pixel) em vez de RGBH (3 amostras).
//
// Compilado para PTX por tools/build_kernels.ps1; o driver compila o PTX para a GPU ao carregar.
// Croma: amostra a esquerda na horizontal e centrada na vertical (MPEG-2/H.264/HEVC).
#include <cuda_fp16.h>
#include <stdint.h>

__device__ void PutRgb(float yy, float cb, float cr, float kr, float kb, __half* dst, size_t i, size_t plane)
{
    float r = yy + 2.f * (1.f - kr) * cr, b = yy + 2.f * (1.f - kb) * cb;
    float g = (yy - kr * r - kb * b) / (1.f - kr - kb);
    dst[i] = __float2half(r);
    dst[plane + i] = __float2half(g);
    dst[2 * plane + i] = __float2half(b);
}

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
    PutRgb(yy, cb, cr, kr, kb, dst, i, plane);
}

// meia resolucao (entrada do modelo de fluxo): media 2x2 do Y e a amostra de croma que cobre o bloco
template <typename T>
__device__ void YuvToRgbHalf(const T* Y, const T* U, const T* V, int sy, int suv, int w, int h, int bits,
                             float kr, float kb, __half* dst, int W, int H)
{
    int x = blockIdx.x * blockDim.x + threadIdx.x, y = blockIdx.y * blockDim.y + threadIdx.y;
    if (x >= W || y >= H) return;
    size_t i = (size_t)y * W + x, plane = (size_t)W * H;
    if (2 * x >= w || 2 * y >= h)
    {
        dst[i] = dst[plane + i] = dst[2 * plane + i] = __float2half(0.f);
        return;
    }
    float s = (float)(1 << (bits - 8));
    int x1 = min(2 * x + 1, w - 1), y1 = min(2 * y + 1, h - 1);
    float ys = (float)Y[(size_t)2 * y * sy + 2 * x] + Y[(size_t)2 * y * sy + x1] + Y[(size_t)y1 * sy + 2 * x] + Y[(size_t)y1 * sy + x1];
    float yy = (ys * 0.25f - 16.f * s) / (219.f * s);
    float cb = ((float)U[(size_t)y * suv + x] - 128.f * s) / (224.f * s), cr = ((float)V[(size_t)y * suv + x] - 128.f * s) / (224.f * s);
    PutRgb(yy, cb, cr, kr, kb, dst, i, plane);
}

// bilinear com borda repetida (o padding "border" do GridSample do RIFE)
template <typename T>
__device__ float Bilin(const T* P, int stride, int w, int h, float x, float y)
{
    x = fminf(fmaxf(x, 0.f), w - 1.f), y = fminf(fmaxf(y, 0.f), h - 1.f);
    int x0 = (int)x, y0 = (int)y, x1 = min(x0 + 1, w - 1), y1 = min(y0 + 1, h - 1);
    float ax = x - x0, ay = y - y0;
    float a = P[(size_t)y0 * stride + x0], b = P[(size_t)y0 * stride + x1], c = P[(size_t)y1 * stride + x0], d = P[(size_t)y1 * stride + x1];
    return (a * (1 - ax) + b * ax) * (1 - ay) + (c * (1 - ax) + d * ax) * ay;
}

// fluxo (em pixels cheios) e peso do quadro a no ponto (px, py) do quadro cheio, a partir da saida em meia
// resolucao [fx_a, fy_a, fx_b, fy_b, mascara] (W x H): sobe 2x bilinear (half_pixel) como o RIFE faz
__device__ void FlowAt(const __half* f, int W, int H, float px, float py, float o[5])
{
    float hx = fminf(fmaxf((px + 0.5f) * 0.5f - 0.5f, 0.f), W - 1.f), hy = fminf(fmaxf((py + 0.5f) * 0.5f - 0.5f, 0.f), H - 1.f);
    int x0 = (int)hx, y0 = (int)hy, x1 = min(x0 + 1, W - 1), y1 = min(y0 + 1, H - 1);
    float ax = hx - x0, ay = hy - y0;
    size_t plane = (size_t)W * H;
    for (int c = 0; c < 5; c++)
    {
        const __half* p = f + c * plane;
        float a = __half2float(p[(size_t)y0 * W + x0]), b = __half2float(p[(size_t)y0 * W + x1]);
        float cc = __half2float(p[(size_t)y1 * W + x0]), d = __half2float(p[(size_t)y1 * W + x1]);
        o[c] = (a * (1 - ax) + b * ax) * (1 - ay) + (cc * (1 - ax) + d * ax) * ay;
    }
    for (int c = 0; c < 4; c++) o[c] *= 2.f;
    o[4] = 1.f / (1.f + __expf(-o[4]));
}

// Protecao contra corte de cena no 4K (o grafo de 1080p ja faz isso dentro do modelo, ver tools/export_onnx.py): erro medio
// |warp0 - warp1| do Y numa grade de 1 a cada 4 pixels. Quadros calmos < 0,05, cortes > 0,16 (medido em 959 pares reais).
template <typename T>
__device__ void WarpErr(const T* a, const T* b, int w, int h, int bits, const __half* f, int W, int H, float* sum)
{
    int x = 4 * (blockIdx.x * blockDim.x + threadIdx.x), y = 4 * (blockIdx.y * blockDim.y + threadIdx.y);
    float e = 0.f, fl[5];
    if (x < w && y < h)
    {
        FlowAt(f, W, H, x, y, fl);
        e = fabsf(Bilin(a, w, w, h, x + fl[0], y + fl[1]) - Bilin(b, w, w, h, x + fl[2], y + fl[3])) / (float)((1 << bits) - 1);
    }
    for (int o = 16; o > 0; o >>= 1) e += __shfl_down_sync(0xffffffff, e, o);
    if (((threadIdx.y * blockDim.x + threadIdx.x) & 31) == 0) atomicAdd(sum, e);  // lane 0 de cada warp (16x16 = 8 warps)
}

// warp + mistura do RIFE direto no YUV (as duas operacoes sao lineares, entao equivalem ao RGB): uma thread
// por amostra de croma, escreve os 2x2 Y dela. a, b e o: Y+U+V contiguos, w x h, croma (w+1)/2 x (h+1)/2.
template <typename T>
__device__ void WarpYuv(const T* a, const T* b, T* o, int w, int h, int bits, const __half* f, int W, int H, const float* gerr, float t)
{
    int i = blockIdx.x * blockDim.x + threadIdx.x, j = blockIdx.y * blockDim.y + threadIdx.y;
    int cw = (w + 1) / 2, ch = (h + 1) / 2;
    if (i >= cw || j >= ch) return;
    float maxv = (float)((1 << bits) - 1), fl[5];
    // mesma regra do grafo ONNX (tools/export_onnx.py), limites um pouco menores porque o erro e so de luma e o fluxo e de meia resolucao: o erro medio de |warp0 - warp1| diz quanto confiar no fluxo.
    // ate 0,03 e o RIFE puro, de 0,075 em diante so a mistura dos dois quadros (borrao de movimento, sem manchas) e acima
    // de 0,17 e corte de cena: sai o quadro original mais proximo em vez de uma dissolucao
    float mean = *gerr / (float)(((w + 3) / 4) * ((h + 3) / 4));
    float trust = fminf(fmaxf((0.075f - mean) * (1.f / 0.045f), 0.f), 1.f);
    float cut = fminf(fmaxf((0.17f - mean) * (1.f / 0.06f), 0.f), 1.f);
    const T* nearY = t >= 0.49f ? b : a;
    for (int dy = 0; dy < 2; dy++)
        for (int dx = 0; dx < 2; dx++)
        {
            int x = 2 * i + dx, y = 2 * j + dy;
            if (x >= w || y >= h) continue;
            FlowAt(f, W, H, x, y, fl);
            float v = fl[4] * Bilin(a, w, w, h, x + fl[0], y + fl[1]) + (1 - fl[4]) * Bilin(b, w, w, h, x + fl[2], y + fl[3]);
            float nr = (float)nearY[(size_t)y * w + x], ba = (float)a[(size_t)y * w + x], bb = (float)b[(size_t)y * w + x];
            float base = nr + (ba + (bb - ba) * t - nr) * cut;
            v = base + (v - base) * trust;
            o[(size_t)y * w + x] = (T)fminf(fmaxf(rintf(v), 0.f), maxv);
        }
    FlowAt(f, W, H, 2.f * i, 2.f * j + 0.5f, fl);  // croma: a esquerda na horizontal, centrada na vertical
    size_t ys = (size_t)w * h, cs = (size_t)cw * ch;
    for (int p = 0; p < 2; p++)
    {
        const T *pa = a + ys + p * cs, *pb = b + ys + p * cs;
        float v = fl[4] * Bilin(pa, cw, cw, ch, i + fl[0] * 0.5f, j + fl[1] * 0.5f) + (1 - fl[4]) * Bilin(pb, cw, cw, ch, i + fl[2] * 0.5f, j + fl[3] * 0.5f);
        float nr = (float)(t >= 0.49f ? pb : pa)[(size_t)j * cw + i], ba = (float)pa[(size_t)j * cw + i], bb = (float)pb[(size_t)j * cw + i];
        float base = nr + (ba + (bb - ba) * t - nr) * cut;
        v = base + (v - base) * trust;
        o[ys + p * cs + (size_t)j * cw + i] = (T)fminf(fmaxf(rintf(v), 0.f), maxv);
    }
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

// tarjas pretas (letterbox): o fluxo entorta a borda onde algo passa rente a tarja. Por coluna, as linhas do topo e da base que sao
// pretas nos DOIS quadros de origem (sem interrupcao desde a borda) nao tem conteudo nenhum para interpolar: copia do quadro a.
// Quadro escuro por inteiro cai aqui tambem e fica igual ao original, que e preto de qualquer jeito. Y+U+V contiguos, como WarpYuv.
// Com tarja de verdade (>= 1/32 da altura, vista em 16 colunas), as poucas linhas de imagem coladas nela recebem so a mistura dos
// dois quadros (a borda da imagem e reta nos dois): o RIFE ali ondula o contorno.
template <typename T>
__device__ void BarFix(const T* a, const T* b, T* o, int w, int h, int bits, float t)
{
    int x = blockIdx.x * blockDim.x + threadIdx.x;
    if (x >= w) return;
    int thr = 18 << (bits - 8), top = 0, bot = 0, gt = h, gb = h;
    for (int k = 0; k < 16; k++)  // tarja: menor extensao preta entre 16 colunas espalhadas
    {
        int px = (int)((long long)(w - 1) * k / 15), tt = 0, bb = 0;
        while (tt < h && a[(size_t)tt * w + px] <= thr && b[(size_t)tt * w + px] <= thr) tt++;
        while (bb < h - tt && a[(size_t)(h - 1 - bb) * w + px] <= thr && b[(size_t)(h - 1 - bb) * w + px] <= thr) bb++;
        gt = min(gt, tt);
        gb = min(gb, bb);
    }
    while (top < h && a[(size_t)top * w + x] <= thr && b[(size_t)top * w + x] <= thr) top++;
    while (bot < h - top && a[(size_t)(h - 1 - bot) * w + x] <= thr && b[(size_t)(h - 1 - bot) * w + x] <= thr) bot++;
    int band = max(4, h / 180), cw = (w + 1) / 2, ch = (h + 1) / 2, cx = x / 2;
    size_t uo = (size_t)w * h, vo = uo + (size_t)cw * ch;
    int t0 = gt >= h / 32 && gt < h ? gt : -1, b0 = gb >= h / 32 && gb < h ? h - gb : -1;  // primeira linha de imagem abaixo do topo / acima da base
    for (int y = 0; y < top; y++) o[(size_t)y * w + x] = a[(size_t)y * w + x];
    for (int y = h - bot; y < h; y++) o[(size_t)y * w + x] = a[(size_t)y * w + x];
    for (int i = 0; i < band; i++)
    {
        int y = t0 >= 0 ? t0 + i : -1, z = b0 >= 0 ? b0 - 1 - i : -1;
        if (y >= top && y < h - bot) o[(size_t)y * w + x] = (T)(a[(size_t)y * w + x] + ((float)b[(size_t)y * w + x] - a[(size_t)y * w + x]) * t + 0.5f);
        if (z >= top && z < h - bot) o[(size_t)z * w + x] = (T)(a[(size_t)z * w + x] + ((float)b[(size_t)z * w + x] - a[(size_t)z * w + x]) * t + 0.5f);
    }
    if (x & 1) return;
    for (int y = 0; y < top / 2; y++) { o[uo + (size_t)y * cw + cx] = a[uo + (size_t)y * cw + cx]; o[vo + (size_t)y * cw + cx] = a[vo + (size_t)y * cw + cx]; }
    for (int y = (h - bot + 1) / 2; y < ch; y++) { o[uo + (size_t)y * cw + cx] = a[uo + (size_t)y * cw + cx]; o[vo + (size_t)y * cw + cx] = a[vo + (size_t)y * cw + cx]; }
    for (int i = 0; i < band / 2 + 1; i++)
    {
        int y = t0 >= 0 ? (t0 + 1) / 2 + i : -1, z = b0 >= 0 ? b0 / 2 - 1 - i : -1;
        for (int c = 0; c < 2; c++)
        {
            size_t co = c ? vo : uo;
            if (y >= top / 2 && y < (h - bot + 1) / 2) o[co + (size_t)y * cw + cx] = (T)(a[co + (size_t)y * cw + cx] + ((float)b[co + (size_t)y * cw + cx] - a[co + (size_t)y * cw + cx]) * t + 0.5f);
            if (z >= top / 2 && z < (h - bot + 1) / 2) o[co + (size_t)z * cw + cx] = (T)(a[co + (size_t)z * cw + cx] + ((float)b[co + (size_t)z * cw + cx] - a[co + (size_t)z * cw + cx]) * t + 0.5f);
        }
    }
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
__global__ void yuv2rgb_half_u8(const uint8_t* Y, const uint8_t* U, const uint8_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb, __half* dst, int W, int H)
{
    YuvToRgbHalf(Y, U, V, sy, suv, w, h, bits, kr, kb, dst, W, H);
}
__global__ void yuv2rgb_half_u16(const uint16_t* Y, const uint16_t* U, const uint16_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb, __half* dst, int W, int H)
{
    YuvToRgbHalf(Y, U, V, sy, suv, w, h, bits, kr, kb, dst, W, H);
}
__global__ void warp_u8(const uint8_t* a, const uint8_t* b, uint8_t* o, int w, int h, int bits, const __half* f, int W, int H, const float* gerr, float t)
{
    WarpYuv(a, b, o, w, h, bits, f, W, H, gerr, t);
}
__global__ void warp_u16(const uint16_t* a, const uint16_t* b, uint16_t* o, int w, int h, int bits, const __half* f, int W, int H, const float* gerr, float t)
{
    WarpYuv(a, b, o, w, h, bits, f, W, H, gerr, t);
}
__global__ void warp_err_u8(const uint8_t* a, const uint8_t* b, int w, int h, int bits, const __half* f, int W, int H, float* sum)
{
    WarpErr(a, b, w, h, bits, f, W, H, sum);
}
__global__ void warp_err_u16(const uint16_t* a, const uint16_t* b, int w, int h, int bits, const __half* f, int W, int H, float* sum)
{
    WarpErr(a, b, w, h, bits, f, W, H, sum);
}
__global__ void rgb2yuv_u8(const __half* src, int W, int H, uint8_t* Y, uint8_t* U, uint8_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb)
{
    RgbToYuv(src, W, H, Y, U, V, sy, suv, w, h, bits, kr, kb);
}
__global__ void rgb2yuv_u16(const __half* src, int W, int H, uint16_t* Y, uint16_t* U, uint16_t* V, int sy, int suv, int w, int h, int bits, float kr, float kb)
{
    RgbToYuv(src, W, H, Y, U, V, sy, suv, w, h, bits, kr, kb);
}
__global__ void bar_fix_u8(const uint8_t* a, const uint8_t* b, uint8_t* o, int w, int h, int bits, float t)
{
    BarFix(a, b, o, w, h, bits, t);
}
__global__ void bar_fix_u16(const uint16_t* a, const uint16_t* b, uint16_t* o, int w, int h, int bits, float t)
{
    BarFix(a, b, o, w, h, bits, t);
}
}
