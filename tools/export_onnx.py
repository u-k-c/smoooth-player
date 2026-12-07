"""Practical-RIFE 4.25 / 4.25_lite (PyTorch) -> ONNX no formato do lotus_interp.

    pip install torch onnx --index-url https://download.pytorch.org/whl/cpu   (so para exportar, nao vai no app)
    python tools/export_onnx.py 4.25 -o runtime\\models\\rife
    python tools/export_onnx.py 4.25_lite -o runtime\\models\\rife --flow-only   # variante de 4K (ex-rife_scale.py)

Gera rife_v<versao>.onnx: entrada [1, 11, h, w] = img0 RGB, img1 RGB, timestep, grade x, grade y, 2/(w-1), 2/(h-1)
(a grade e o 2/(w-1) vem do plugin, assim o grafo aceita qualquer tamanho); saida [1, 3, h, w].
Com --flow-only gera rife_v<versao>.onnx_scale0.5.onnx: para antes do warp final e devolve o fluxo (4 canais) e a mascara
antes do sigmoid (1), na resolucao da entrada, com a saida chamada lotus_flow_mask. O lotus_interp roda esse grafo em meia
resolucao e faz o warp e a mistura em resolucao cheia num kernel CUDA, direto no YUV (4K).

Sem --flow-only o grafo tambem faz a "mascara de artefato" que o SVP faz: onde o fluxo nao e confiavel (corte de cena, fogo, carro
em alta velocidade) as duas imagens warpadas discordam, e ali sai o quadro original mais proximo em vez do quadro inventado
(mancha de outra cena). --no-fallback gera o grafo puro, que o check_export_onnx.py compara com o RIFE original.

Os pesos sao os oficiais do hzwer (MIT), conferidos por SHA-256. A arquitetura segue Practical-RIFE (hzwer, MIT) e
vs-rife (HolyWu, MIT); os warps de imagem e de features que usam o mesmo fluxo viram um GridSample so (batch 2).
"""
import argparse
import hashlib
import sys
import urllib.request
import zipfile
from pathlib import Path

import onnx
import torch
import torch.nn as nn
import torch.nn.functional as F

# nome: (canais dos 5 blocos, escalas, sha256 do flownet.pkl, onde baixar)
# O Google Drive do autor estoura a cota com frequencia, entao baixamos de espelhos: o conteudo e o mesmo (o SHA-256 confere).
# Se um espelho sumir, baixe o flownet.pkl do README do Practical-RIFE e use --weights.
MODELS = {
    "4.25": (
        (192, 128, 96, 64, 32), (16, 8, 4, 2, 1),
        "6615790efd627772917205db291f51cd392528a157ecbb2ecaeec3bff8eb6de2",
        "https://github.com/sourcoding/filmrestore8mm-models/releases/download/rife-4.25/flownet.pkl",
    ),
    "4.25_lite": (
        (192, 128, 96, 64, 24), (32, 16, 8, 4, 1),
        "81cdba223fe72a120130cc8552e5d2ecac824259d406f0c15323b3decf96b8b1",
        "https://huggingface.co/anon0077/RIFE-Models/resolve/main/RIFE_v4.25.lite.zip",  # zip original do autor
    ),
}


# Mascara de artefato (medida em 1080p numa cena de tiroteio, 24 fps, pares reais de quadros):
# erro = |warp0 - warp1| medio nos canais. Quadros calmos ficam em 0,006-0,025; movimento forte onde o RIFE estilhaca
# a imagem em manchas, em 0,066-0,10; cortes de cena, acima de 0,27.
# So o erro do quadro inteiro decide o quanto confiar no RIFE (o erro local em borda de oclusao e normal, o RIFE resolve e
# a mascara local so rasgava a borda: medido). A mascara local ficou so para regioes realmente quebradas, bem suavizada.
# de 0,036 a 0,052 o quadro inteiro passa do RIFE direto para o quadro original mais proximo: nesses pares o RIFE rasgava a
# imagem (tiroteio, 2026-12-07) e a mistura virava imagem dupla. Em 600 pares de cenas normais nenhum passa de 0,036.
# Nao baixar de 0,036: entre 0,022 e 0,035 ha camera na mao e panoramica, onde o RIFE acerta (medido).
TRUST_LO, TRUST_HI = 0.036, 0.052  # erro medio do quadro: ate 0,036 e RIFE puro
CUT_LO, CUT_HI = 0.036, 0.052  # o que substitui o RIFE: o quadro mais proximo (abaixo de CUT_LO, a mistura dos dois)
PIX_POOL, PIX_PASSES = 15, 3  # suavizacao do erro local (3 passes de media 15x15, bordas macias)
PIX_LO, PIX_HI = 0.12, 0.30  # erro local suavizado: so aqui o pedaco quebrado vira mistura


def conv(i, o, k=3, s=1, p=1):
    return nn.Sequential(nn.Conv2d(i, o, k, s, p), nn.LeakyReLU(0.2, True))


class Head(nn.Module):
    def __init__(self):
        super().__init__()
        self.cnn0 = nn.Conv2d(3, 16, 3, 2, 1)
        self.cnn1 = nn.Conv2d(16, 16, 3, 1, 1)
        self.cnn2 = nn.Conv2d(16, 16, 3, 1, 1)
        self.cnn3 = nn.ConvTranspose2d(16, 4, 4, 2, 1)
        self.relu = nn.LeakyReLU(0.2, True)

    def forward(self, x):
        x = self.relu(self.cnn0(x))
        x = self.relu(self.cnn1(x))
        x = self.relu(self.cnn2(x))
        return self.cnn3(x)


class ResConv(nn.Module):
    def __init__(self, c):
        super().__init__()
        self.conv = nn.Conv2d(c, c, 3, 1, 1)
        self.beta = nn.Parameter(torch.ones((1, c, 1, 1)))
        self.relu = nn.LeakyReLU(0.2, True)

    def fold(self):
        """relu(conv(x) * beta + x) vira relu(conv'(x)): beta entra no peso e o x entra como um nucleo identidade.
        Tira ~80 somas/multiplicacoes sobre mapas grandes do grafo (o TensorRT nao as funde na convolucao)."""
        w, c = self.conv.weight, self.conv.weight.shape[0]
        with torch.no_grad():
            w.mul_(self.beta.view(-1, 1, 1, 1))
            self.conv.bias.mul_(self.beta.view(-1))
            w[range(c), range(c), 1, 1] += 1.0

    def forward(self, x):
        return self.relu(self.conv(x))  # depois de fold()


class IFBlock(nn.Module):
    def __init__(self, in_planes, c):
        super().__init__()
        self.conv0 = nn.Sequential(conv(in_planes, c // 2, 3, 2, 1), conv(c // 2, c, 3, 2, 1))
        self.convblock = nn.Sequential(*[ResConv(c) for _ in range(8)])
        self.lastconv = nn.Sequential(nn.ConvTranspose2d(c, 4 * 13, 4, 2, 1), nn.PixelShuffle(2))

    def forward(self, x, flow, scale):
        if flow is not None:  # o fluxo anterior entra junto, um Resize so (a divisao por scale e linear: vale antes)
            x = torch.cat((x, flow * (1.0 / scale)), 1)
        if scale != 1:  # escala 1: o Resize seria uma copia inutil
            x = F.interpolate(x, scale_factor=1.0 / scale, mode="bilinear")
        tmp = self.lastconv(self.convblock(self.conv0(x)))
        if scale != 1:
            tmp = F.interpolate(tmp, scale_factor=scale, mode="bilinear")
        flow, mask, feat = tmp.split([4, 1, 8], 1)  # split e nao fatias: o TensorRT nao copia
        return flow * scale, mask, feat


class IFNet(nn.Module):
    """Os nomes dos submodulos sao os do flownet.pkl (block0..4, encode)."""

    def __init__(self, channels, scales, flow_only, fallback=True):
        super().__init__()
        self.fallback = fallback
        self.block0 = IFBlock(7 + 8, channels[0])
        for i, c in enumerate(channels[1:], 1):
            setattr(self, f"block{i}", IFBlock(8 + 4 + 8 + 8, c))
        self.encode = Head()
        self.scales, self.flow_only = scales, flow_only

    def forward(self, x):
        img0, img1, t, grid, div = x.split([3, 3, 1, 2, 2], 1)
        img = torch.cat((img0, img1), 0)  # [2, 3, h, w]: quadro 0 e quadro 1 em batch

        def warp(src, flow):  # mesmo fluxo para os dois quadros: um GridSample so
            fl = flow.reshape(2, 2, flow.shape[2], flow.shape[3]) * div  # [fluxo p/ quadro 0; fluxo p/ quadro 1]
            return F.grid_sample(src, (grid + fl).permute(0, 2, 3, 1), mode="bilinear", padding_mode="border", align_corners=True)

        def pack(p):  # [2, c, h, w] -> [1, 2c, h, w]: so um Reshape, sem copiar canal a canal
            return p.reshape(1, -1, p.shape[2], p.shape[3])

        f = self.encode(img)
        src = torch.cat((img, f), 1)  # imagem e features andam juntas no warp
        flow = None
        for i, s in enumerate(self.scales):
            blk = getattr(self, f"block{i}")
            if flow is None:
                flow, mask, feat = blk(torch.cat((pack(img), pack(f), t), 1), None, s)  # img0 img1 f0 f1 t
            else:
                fd, mask, feat = blk(torch.cat((pack(warp(src, flow)), t, mask, feat), 1), flow, s)
                flow = flow + fd
        if self.flow_only:
            return torch.cat((flow, mask), 1)
        w0, w1 = warp(img, flow).split(1, 0)
        m = torch.sigmoid(mask)
        rife = w0 * m + w1 * (1 - m)
        if not self.fallback:
            return rife
        err = (w0 - w1).abs().mean(1, keepdim=True)
        local = err
        for _ in range(PIX_PASSES):
            local = F.avg_pool2d(local, PIX_POOL, 1, PIX_POOL // 2, count_include_pad=False)
        whole = err.mean((2, 3), keepdim=True)
        conf = ((PIX_HI - local) * (1 / (PIX_HI - PIX_LO))).clamp(0, 1)
        trust = ((TRUST_HI - whole) * (1 / (TRUST_HI - TRUST_LO))).clamp(0, 1)
        cut = ((CUT_HI - whole) * (1 / (CUT_HI - CUT_LO))).clamp(0, 1)  # 0 = corte de cena
        r = ((t - 0.49) * 100).clamp(0, 1)  # t >= 0,5: o quadro 1 e o mais proximo
        near = img0 + (img1 - img0) * r
        # onde o fluxo falha (movimento rapido) a mistura dos dois quadros move o objeto como borrao de movimento, sem
        # tranco; no corte a mistura seria uma dissolucao, ai fica o quadro mais proximo
        base = near + (img0 + (img1 - img0) * t - near) * cut
        return base + (rife - base) * (conf * trust)


def permute_inputs(net):
    """Os blocos 1..4 recebem a imagem e as features ja warpadas na ordem que o Reshape entrega (img0 f0 img1 f1) em vez
    da original (img0 img1 f0 f1): troca os canais de entrada do primeiro conv no peso, o resultado e o mesmo."""
    perm = [0, 1, 2, 6, 7, 8, 9, 3, 4, 5, 10, 11, 12, 13] + list(range(14, 28))
    for i in range(1, len(net.scales)):
        w = getattr(net, f"block{i}").conv0[0][0].weight
        with torch.no_grad():
            w.copy_(w[:, perm].clone())


def load_weights(name, path):
    _, _, sha, url = MODELS[name]
    if path is None:
        path = Path(f"flownet_rife_{name}.pkl")
        if not path.exists():
            print(f"baixando {url}")
            urllib.request.urlretrieve(url, path)
            if url.endswith(".zip"):  # zip original do autor: o peso e train_log/flownet.pkl
                with zipfile.ZipFile(path) as z:
                    data = z.read("train_log/flownet.pkl")
                Path(path).write_bytes(data)
    got = hashlib.sha256(Path(path).read_bytes()).hexdigest()
    if got != sha:
        sys.exit(f"SHA-256 de {path} nao confere ({got}, esperado {sha}). Baixe o flownet.pkl do README do "
                 f"Practical-RIFE e passe com --weights.")
    sd = torch.load(path, map_location="cpu", weights_only=True)
    return {k.removeprefix("module."): v for k, v in sd.items()}


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("model", choices=MODELS)
    ap.add_argument("-o", "--out", type=Path, default=Path("."))
    ap.add_argument("--weights", type=Path, help="flownet.pkl ja baixado (confere o SHA-256 do mesmo jeito)")
    ap.add_argument("--flow-only", action="store_true", help="variante de 4K: saida lotus_flow_mask")
    ap.add_argument("--no-fallback", action="store_true", help="sem a mascara de artefato (para o check_export_onnx.py)")
    a = ap.parse_args()

    channels, scales, _, _ = MODELS[a.model]
    net = IFNet(channels, scales, a.flow_only, not a.no_fallback).eval()
    sd = load_weights(a.model, a.weights)
    missing, unexpected = net.load_state_dict(sd, strict=False)
    unexpected = [k for k in unexpected if not k.startswith(("teacher.", "caltime.", "contextnet.", "unet."))]
    if missing or unexpected:
        sys.exit(f"pesos nao casam com a arquitetura: faltam {missing[:3]}, sobram {unexpected[:3]}")
    for m in net.modules():
        if isinstance(m, ResConv):
            m.fold()
    permute_inputs(net)

    a.out.mkdir(parents=True, exist_ok=True)
    dst = a.out / (f"rife_v{a.model}.onnx_scale0.5.onnx" if a.flow_only else f"rife_v{a.model}.onnx")
    out_name = "lotus_flow_mask" if a.flow_only else "output"
    h, w = 256, 384  # so para tracar; h e w saem dinamicos
    x = torch.zeros(1, 11, h, w)
    with torch.no_grad():
        torch.onnx.export(net, (x,), str(dst), input_names=["input"], output_names=[out_name], opset_version=17,
                          dynamo=False, dynamic_axes={"input": {2: "height", 3: "width"}, out_name: {2: "height", 3: "width"}})
    onnx.checker.check_model(onnx.load(str(dst)))
    print(dst)


if __name__ == "__main__":
    main()
