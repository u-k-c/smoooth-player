namespace Lotus.Player;

/// <summary>
/// Governor: quando a GPU nao da conta (ex.: um jogo usando a placa), pausa o RIFE em vez de deixar a
/// reproducao desabar, e tenta de novo depois de 10 s, 20 s, 40 s... A pausa e o A/B do plugin
/// (instantaneo, sem reiniciar o filtro): o video segue na cadencia original.
/// ponytail: so liga/desliga; trocar o fps alvo exige reiniciar o filtro (~1 s de engasgo), fica para quando o
/// A/B nao bastar.
/// </summary>
public sealed class Governor
{
    public const double BadDropsPerSecond = 5;  // ~8% dos quadros a 60 fps
    private const double FirstBackoff = 10, MaxBackoff = 160, StableAfter = 60;

    private double _lastDrops = double.NaN, _lastT, _onSince, _pausedUntil = -1, _backoff = FirstBackoff;
    private int _bad;

    public bool Paused => _pausedUntil >= 0;

    /// <summary>Periodo de carencia (abertura do filtro, pulo): as perdas daqui nao contam, mas o contador segue de onde esta.</summary>
    public void Rebase(double t, double drops)
    {
        if (!double.IsFinite(drops)) return;
        (_lastDrops, _lastT, _bad) = (drops, t, 0);
    }

    public void Reset()
    {
        _lastDrops = double.NaN;
        _pausedUntil = -1;
        _backoff = FirstBackoff;
        _bad = 0;
    }

    /// <summary>
    /// t em segundos (monotonico); drops = frame-drop-count do mpv (pode zerar ao repetir o arquivo).
    /// Devolve false para pausar o RIFE, true para voltar, null para manter.
    /// </summary>
    public bool? Update(double t, double drops)
    {
        if (!double.IsFinite(drops)) return null;
        if (double.IsNaN(_lastDrops))
        {
            (_lastDrops, _lastT, _onSince) = (drops, t, t);
            return null;
        }
        if (t - _lastT < 1) return null;
        double rate = Math.Max(0, drops - _lastDrops) / (t - _lastT);
        (_lastDrops, _lastT) = (drops, t);

        if (Paused)
        {
            if (t < _pausedUntil) return null;
            (_pausedUntil, _onSince, _bad) = (-1, t, 0);
            return true;
        }
        if (t - _onSince > StableAfter) _backoff = FirstBackoff;  // ficou estavel: esquece as falhas antigas
        _bad = rate >= BadDropsPerSecond ? _bad + 1 : 0;
        if (_bad < 2) return null;  // 2 s seguidos ruins: nao reage a um soluco
        _pausedUntil = t + _backoff;
        _backoff = Math.Min(_backoff * 2, MaxBackoff);
        _bad = 0;
        return false;
    }

    /// <summary>Cenario de GPU disputada: pausa, tenta de novo, recua cada vez mais, e volta ao normal.</summary>
    public static void SelfTest()
    {
        var g = new Governor();
        double t = 0, drops = 0;
        bool? Step(double rate) { t += 1; drops += rate; return g.Update(t, drops); }
        void Expect(bool cond, string what) { if (!cond) throw new Exception($"Governor: {what}"); }

        g.Update(0, 0);
        for (int i = 0; i < 30; i++) Expect(Step(1) is null, "reagiu a perdas baixas");
        Expect(Step(30) is null, "reagiu a 1 s ruim");
        Expect(Step(30) == false, "nao pausou com 2 s ruins");
        for (int i = 0; i < 9; i++) Expect(Step(0) is null, "voltou antes de 10 s");
        Expect(Step(0) == true, "nao tentou de novo em 10 s");
        Step(30);
        Expect(Step(30) == false, "nao pausou de novo");
        for (int i = 0; i < 19; i++) Expect(Step(0) is null, "backoff nao dobrou");
        Expect(Step(0) == true, "nao tentou de novo em 20 s");
        drops = 0;  // arquivo repetiu: contador zerou
        for (int i = 0; i < 70; i++) Expect(Step(0) is null, "reagiu ao contador zerado");
        Step(30);
        Expect(Step(30) == false, "nao pausou apos periodo estavel");
        for (int i = 0; i < 9; i++) Step(0);
        Expect(Step(0) == true, "backoff nao voltou a 10 s depois de estavel");
        g.Rebase(t, drops + 500);  // carencia: 500 perdas num pulo nao contam
        drops += 500;
        Expect(Step(0) is null && Step(0) is null && Step(0) is null, "contou perdas da carencia");
    }
}
