# lotus_adapt - motor adaptativo

Implementado em C# dentro do player, nao em codigo nativo: `app/Lotus.Player/HwProbe.cs`, `Benchmarker.cs`,
`Interpolation.cs` (Planner) e `Governor.cs`. Abaixo fica o desenho original, com itens ainda nao feitos
(ADLX/IGCL, Vulkan, temperatura).

Quatro peças, nesta ordem de construção:

1. HwProbe      DXGI (fabricante, VRAM dedicada, LUID), NVML / ADLX / IGCL (clocks,
                temperatura, PCIe, tensor cores), Vulkan como fallback universal,
                Hz e VRR do monitor (DXGI_OUTPUT_DESC1 / DisplayConfig), bateria.
2. Benchmarker  mede capacidade de síntese por (backend, modelo, scale, resolução);
                roda em segundo plano, constrói engines TRT, cacheia por GPU+driver+versão.
3. Planner      escolhe fps alvo, backend, modelo e scale antes de tocar cada vídeo
                (resolução, fps de origem, Hz do monitor, VRAM livre, energia, preferência).
4. Governor     controlador em tempo real: lê fila de quadros, tempo de inferência
                (eventos CUDA), estatísticas de apresentação e temperatura; desce rápido
                e sobe devagar pela escada de qualidade sem travar o vídeo.

Interface comum de motor: IInterpolator { prepare, interpolate(a, b, t), benchmark }.
Versão de bancada em Python: prototype/autotune.py.
