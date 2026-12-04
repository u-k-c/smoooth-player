# Fase 0 - prova de viabilidade no seu PC

Objetivo: responder com números, em 1 a 2 dias, a pergunta "o RIFE em TensorRT
segura 24→60 em tempo real na RTX 5060 Ti, em 1080p e em 4K?". Não escreve
código de produto: usa mpv + VapourSynth + vs-mlrt, o mesmo caminho que o SVP usa.

> Não testei estes scripts no Windows (fiz no container, contra o `vsmlrt.py`
> 3.23.2 da branch master). Se algo quebrar, o erro mais provável é de caminho
> de plugin, não de lógica: rode `check_env.ps1` e me mande a saída.

## 1. Instalar (uma vez)

| Peça | Versão de referência (dez/2026) | Onde |
|---|---|---|
| Driver NVIDIA | R580 ou mais novo (CUDA 13 exige) | nvidia.com |
| Python | 3.12 ou 3.13, 64 bits | python.org |
| VapourSynth | R74+ via pip (o R74 mudou a pasta de plugins) | `pip install vapoursynth` |
| vs-mlrt | v15.16 (TensorRT 10.16, CUDA 13.2); evite as v16.x "test" | github.com/AmusementClub/vs-mlrt/releases |
| mpv | 0.41/0.42, build Windows x86_64 (shinchiro ou zhongfly) | mpv.io/installation |
| Leitor p/ benchmark | BestSource (`bs`) | `vsrepo install bs` ou pip |
| Opcional | misc (detecção de cena) | `vsrepo install misc` |

```powershell
# pasta do projeto
cd C:\dev\smoooth\prototype
py -3.12 -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install vapoursynth vsrepo
vapoursynth config                 # siga o que ele pedir (VC++ redist etc.)
vapoursynth register-install       # define VSSCRIPT_PATH para o mpv achar o VS
python -c "import vapoursynth; print(vapoursynth.get_plugin_dir())"   # anote esta pasta
```

vs-mlrt: baixe da release v15.16 o pacote **vsmlrt-windows-x64-tensorrt** e o
pacote de **modelos** (se o RIFE escolhido não estiver nele, pegue na tag
`external-models`). Extraia tudo na pasta de plugins anotada acima, de modo que
fique assim:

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
.\run.ps1 C:\videos\anime_1080p.mkv -Fps 60 -Model 4.22_lite
.\run.ps1 C:\videos\filme_4k.mkv -Fps 60 -Model 4.22_lite -Scale 0.5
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
| Bench 1080p 24→60, RIFE 4.22 lite | ≥ 80 fps (folga ≥ 1,3x) |
| Bench 1080p 24→120 | ≥ 120 fps (se não, 120/144 fica para modelo mais leve) |
| Bench 4K 24→60, scale 0.5 | ≥ 60 fps; se só ≥ 48, MVP 4K sai como 24→48 |
| Player 1080p, 10 min | 0 drops após o aquecimento, áudio sem deriva perceptível |
| Seek / pausa | volta a fluir em < 1 s |
| Qualidade (olho) | anime com panorâmica e texto, filme com grão: sem "derretimento" óbvio |

Se 1080p passar com folga, o projeto é viável e segue para a fase 1.
Se não passar, rode de novo com `--streams 3` e com o modelo `4.22_lite`
antes de concluir qualquer coisa.

## 5. Linha de base (recomendado)

Instale o **SVP 4 Pro em teste de 30 dias** com o RIFE em TensorRT e toque os
mesmos arquivos. Se o protótipo ficar no mesmo patamar de fps e qualidade, o motor está certo.
