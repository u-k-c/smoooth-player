# Fase 0 - prova de viabilidade no seu PC

> Fase concluida. O app nao usa o vs-mlrt: este guia serve para repetir medidas e comparar. Os modelos RIFE
> 4.4 a 4.6 citados abaixo saem corrompidos no TensorRT 10.16 numa RTX 5060 Ti; use 4.7 ou mais novo.

Objetivo: responder com números, em 1 a 2 dias, a pergunta "o RIFE em TensorRT
segura 24→60 em tempo real na RTX 5060 Ti, em 1080p e em 4K?". Não escreve
código de produto: usa mpv + VapourSynth + vs-mlrt, o mesmo caminho que o SVP usa.

> Testado em 2026-12-04 no PC de desenvolvimento (RTX 5060 Ti, Python 3.14,
> VapourSynth R79, vs-mlrt v15.16). Resultados na issue #1. Se algo quebrar,
> rode `check_env.ps1` e mande a saída.

## 1. Instalar (uma vez)

| Peça | Versão de referência (dez/2026) | Onde |
|---|---|---|
| Driver NVIDIA | R580 ou mais novo (CUDA 13 exige) | nvidia.com |
| Python | 3.12 a 3.14, 64 bits | python.org |
| VapourSynth | **R79** via pip. O R80+ recusa plugins API 3, e o `vstrt.dll` do vs-mlrt v15.16 ainda é API 3 | `pip install vapoursynth==79` |
| onnx | necessário para `scale` diferente de 1.0 | `pip install onnx` |
| vs-mlrt | v15.16 (TensorRT 10.16, CUDA 13.2); evite as v16.x "test" | github.com/AmusementClub/vs-mlrt/releases |
| mpv | 0.41/0.42, build Windows x86_64 (shinchiro ou zhongfly) | mpv.io/installation |
| Leitor p/ benchmark | BestSource (`bs`) | `vsrepo install bs` ou pip |
| Opcional | misc (detecção de cena) | `vsrepo install misc` |

```powershell
# pasta do projeto
cd <pasta do clone>\prototype
py -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install vapoursynth==79 vsrepo onnx
vapoursynth config                 # siga o que ele pedir (VC++ redist etc.)
vapoursynth register-install       # define VSSCRIPT_PATH para o mpv achar o VS
python -c "import vapoursynth; print(vapoursynth.get_plugin_dir())"   # anote esta pasta
```

vs-mlrt: baixe da release v15.16 o pacote **vsmlrt-windows-x64-tensorrt** (dois
volumes, `.7z.001` e `.7z.002`, 2,5 GB) e o pacote de **modelos** (813 MB). Ele
traz só até o RIFE 4.10: os 4.22+ (`rife_v4.22_lite.7z`, `rife_v4.25_lite.7z`...)
vêm da tag `external-models`. Esses arquivos extraem `rife\` e `rife_v2\` na raiz,
então mova as duas pastas para dentro de `models\`. Para extrair, o `7zr.exe` de
7-zip.org basta (o `vsrepo` também precisa dele no PATH com o nome `7z.exe`).
Extraia tudo na pasta de plugins anotada acima, de modo que fique assim:

```
<plugin_dir>\vstrt.dll
<plugin_dir>\vsmlrt-cuda\...        (trtexec, DLLs do TensorRT/CUDA)
<plugin_dir>\models\rife\*.onnx     (e/ou models\rife_v2\)
```

e copie `vsmlrt.py` para `.venv\Lib\site-packages\`. Depois:

```powershell
vsrepo install bs misc
.\check_env.ps1          # deve listar trt: True
```

> Atenção: o mpv tem que achar o **mesmo** Python/VapourSynth. Rode o mpv com o
> venv ativado. Se o mpv disser "could not load VSScript", o `register-install`
> não pegou: confirme a variável `VSSCRIPT_PATH`.

## 2. Medir (benchmark sem player)

```powershell
# 1080p, três modelos, alvos 60 e 120
python bench_rife.py C:\videos\anime_1080p.mkv --target 60 120

# 4K com fluxo óptico em meia resolução
python bench_rife.py C:\videos\filme_4k.mkv --height 2160 --scale 0.5 --target 48 60
```

A primeira rodada de cada modelo/resolução constrói o engine TensorRT (2 a 10
min, a GPU fica a 100% e parece travado; é normal). Copie a tabela final.

## 2b. Perfil automático (autotune)

```powershell
python autotune.py --dry-run                         # só mostra o que detectou
python autotune.py C:\videos\anime_1080p.mkv --heights 1080 2160
python autotune.py --synthetic --heights 1080 1440 2160 --prefer qualidade
.\run.ps1 C:\videos\qualquer.mkv -Auto              # usa o perfil gravado
```

O autotune detecta GPU, VRAM, tensor cores, PCIe, Hz do monitor e bateria;
mede a capacidade de síntese de cada modelo; e escolhe por resolução o melhor
par fps/modelo/scale com folga de 1,3x. O perfil fica em
`%LOCALAPPDATA%\Smoooth\profile.json`. É a versão de bancada do motor
adaptativo do produto (sem o controlador em tempo real, que vem na fase 3).

## 3. Assistir

```powershell
.\run.ps1 C:\videos\anime_1080p.mkv -Fps 60 -Model 4.6
.\run.ps1 C:\videos\filme_4k.mkv -Fps 48 -Model 4.6 -Scale 0.5
.\run.ps1 C:\videos\jogo_30fps.mp4 -Fps display
```

- **F1** liga/desliga a interpolação (comparação A/B).
- **i** abre as estatísticas: olhe *Dropped frames*, *Delayed* e *Mistimed*.
  Em 5 minutos de vídeo, o alvo é zero drops depois dos primeiros segundos.
- O Gerenciador de Tarefas → Desempenho → GPU → gráfico **Compute_0/Cuda**
  mostra quanto do TensorRT você está usando. Abaixo de ~80% = folga.

## 4. Critérios de "passou"

| Teste | Passa se |
|---|---|
| Bench 1080p 24→60, RIFE 4.6 | ≥ 80 fps (folga ≥ 1,3x). Medido: 86,5 fps |
| Bench 1080p 24→120 | ≥ 120 fps (se não, 120/144 fica para modelo mais leve) |
| Bench 4K 24→60, scale 0.5 | ≥ 60 fps; se só ≥ 48, MVP 4K sai como 24→48 |
| Player 1080p, 10 min | 0 drops após o aquecimento, áudio sem deriva perceptível |
| Seek / pausa | volta a fluir em < 1 s |
| Qualidade (olho) | anime com panorâmica e texto, filme com grão: sem "derretimento" óbvio |

Se 1080p passar com folga, o projeto é viável e segue para a fase 1.
Se não passar, rode de novo com `--streams 3` antes de concluir qualquer coisa.
Na 5060 Ti o 4.22_lite é mais lento que o 4.6 (55 contra 86 fps): "lite" não
quer dizer mais rápido que o 4.6, só mais leve que o 4.22 cheio.

## 5. Linha de base (recomendado)

Instale o **SVP 4 Pro em teste de 30 dias** com o RIFE em TensorRT e toque os
mesmos arquivos. Se o protótipo ficar no mesmo patamar de fps e qualidade, o motor está certo.
