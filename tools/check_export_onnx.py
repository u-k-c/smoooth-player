"""Confere um ONNX de tools/export_onnx.py contra uma implementacao independente do RIFE 4.25 (arquitetura original do
Practical-RIFE, sem as fusoes do export: beta e residual separados, warps separados) rodando em PyTorch.

    pip install onnxruntime
    python tools/export_onnx.py 4.25 --no-fallback -o tmp   # o grafo com a mascara de artefato diverge de proposito
    python tools/check_export_onnx.py 4.25 tmp/rife_v4.25.onnx flownet.pkl

Passa se a diferenca maxima ficar abaixo de 5e-3 (fp32; o que sobra e arredondamento, maior no lite por causa da escala 32). Nao serve para o --flow-only.
"""
import sys, numpy as np, torch, torch.nn as nn, torch.nn.functional as F, onnxruntime as ort
def cv(i,o,k=3,s=1,p=1): return nn.Sequential(nn.Conv2d(i,o,k,s,p),nn.LeakyReLU(0.2))
class Head(nn.Module):
    def __init__(s):
        super().__init__(); s.cnn0=nn.Conv2d(3,16,3,2,1); s.cnn1=nn.Conv2d(16,16,3,1,1); s.cnn2=nn.Conv2d(16,16,3,1,1); s.cnn3=nn.ConvTranspose2d(16,4,4,2,1); s.relu=nn.LeakyReLU(0.2)
    def forward(s,x): return s.cnn3(s.relu(s.cnn2(s.relu(s.cnn1(s.relu(s.cnn0(x)))))))
class Res(nn.Module):
    def __init__(s,c): super().__init__(); s.conv=nn.Conv2d(c,c,3,1,1); s.beta=nn.Parameter(torch.ones(1,c,1,1)); s.relu=nn.LeakyReLU(0.2)
    def forward(s,x): return s.relu(s.conv(x)*s.beta+x)
class Blk(nn.Module):
    def __init__(s,i,c):
        super().__init__(); s.conv0=nn.Sequential(cv(i,c//2,3,2,1),cv(c//2,c,3,2,1)); s.convblock=nn.Sequential(*[Res(c) for _ in range(8)]); s.lastconv=nn.Sequential(nn.ConvTranspose2d(c,52,4,2,1),nn.PixelShuffle(2))
    def forward(s,x,flow,sc):
        x=F.interpolate(x,scale_factor=1/sc,mode="bilinear")
        if flow is not None: x=torch.cat((x,F.interpolate(flow,scale_factor=1/sc,mode="bilinear")/sc),1)
        t=F.interpolate(s.lastconv(s.convblock(s.conv0(x))),scale_factor=sc,mode="bilinear"); return t[:,:4]*sc,t[:,4:5],t[:,5:]
class Net(nn.Module):
    def __init__(s,ch,sc):
        super().__init__(); s.block0=Blk(15,ch[0])
        for i,c in enumerate(ch[1:],1): setattr(s,f"block{i}",Blk(28,c))
        s.encode=Head(); s.sc=sc
    def forward(s,A,B,t):
        h,w=A.shape[2:]
        def warp(src,fl):
            gx=torch.linspace(-1,1,w).view(1,1,1,w).expand(1,-1,h,-1); gy=torch.linspace(-1,1,h).view(1,1,h,1).expand(1,-1,-1,w)
            fl=torch.cat([fl[:,0:1]/((w-1)/2),fl[:,1:2]/((h-1)/2)],1)
            return F.grid_sample(src,(torch.cat([gx,gy],1)+fl).permute(0,2,3,1),mode="bilinear",padding_mode="border",align_corners=True)
        T=torch.full((1,1,h,w),t); f0=s.encode(A); f1=s.encode(B); flow=None; wa,wb=A,B
        for i,sc in enumerate(s.sc):
            b=getattr(s,f"block{i}")
            if flow is None: flow,mask,feat=b(torch.cat((A,B,f0,f1,T),1),None,sc)
            else:
                fd,mask,feat=b(torch.cat((wa,wb,warp(f0,flow[:,:2]),warp(f1,flow[:,2:4]),T,mask,feat),1),flow,sc); flow=flow+fd
            wa=warp(A,flow[:,:2]); wb=warp(B,flow[:,2:4])
        m=torch.sigmoid(mask); return wa*m+wb*(1-m)
CFG = {"4.25": ((192, 128, 96, 64, 32), (16, 8, 4, 2, 1)), "4.25_lite": ((192, 128, 96, 64, 24), (32, 16, 8, 4, 1))}
model, onnxp, pkl = sys.argv[1:4]
ch, sc = CFG[model]
h, w = 384, 640
rng = np.random.default_rng(0)
tex = F.avg_pool2d(torch.from_numpy(rng.random((1, 3, h + 8, w + 16), dtype=np.float32)), 5, 1, 2)  # textura suave
tex = (tex - tex.min()) / (tex.max() - tex.min())
net = Net(ch, sc).eval()
r = net.load_state_dict({k.removeprefix("module."): v for k, v in torch.load(pkl, map_location="cpu", weights_only=True).items()}, strict=False)
assert not r.missing_keys, r.missing_keys
s = ort.InferenceSession(onnxp, providers=["CPUExecutionProvider"])
for dx, t in [(8, .5), (16, .25)]:
    a, b = tex[:, :, :h, :w], tex[:, :, 4:4 + h, dx:dx + w]  # b: a deslocada
    with torch.no_grad():
        ref = net(a, b, t).numpy()
    x = np.zeros((1, 11, h, w), np.float32)
    x[0, 0:3], x[0, 3:6], x[0, 6] = a[0].numpy(), b[0].numpy(), t
    x[0, 7], x[0, 8], x[0, 9], x[0, 10] = np.linspace(-1, 1, w)[None, :], np.linspace(-1, 1, h)[:, None], 2 / (w - 1), 2 / (h - 1)
    d = np.abs(s.run(None, {"input": x})[0] - ref)
    print(f"dx={dx} t={t}: diferenca max {d.max():.6f} media {d.mean():.8f} (mudanca vs quadro 0: {np.abs(ref - a.numpy()).mean():.4f})")
    assert d.max() < 5e-3, "ONNX diverge da referencia"
print("OK")
