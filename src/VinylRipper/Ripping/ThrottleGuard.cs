namespace VinylRipper.Ripping;

/// <summary>
/// Freno de una pasada de descarga para cuando YouTube bloquea ("no eres un bot", 429, 403). Una pista
/// que falla así se deja para el reintento y se sigue con la siguiente, pero si YouTube ha cerrado la
/// puerta todas fallarán igual, y seguir insistiendo sólo alarga el bloqueo. Así que, tras
/// <see cref="Threshold"/> pistas seguidas bloqueadas, se hace una pausa; y si al volver siguen bloqueadas
/// sin que haya salido ninguna, se para la pasada (<see cref="Blocked"/>).
/// <para>
/// Lo que devuelven las pistas que ya estaban en marcha al empezar la pausa no cuenta para la racha de
/// después: empezaron con YouTube bloqueando.
/// </para>
/// </summary>
/// <param name="now">Reloj (para los tests); null = la hora real.</param>
public sealed class ThrottleGuard(TimeSpan pause, Func<DateTimeOffset>? now = null)
{
    /// <summary>Pistas seguidas bloqueadas por YouTube que hacen parar a esperar.</summary>
    public const int Threshold = 5;

    /// <summary>Cuánto se espera antes de volver a probar.</summary>
    public static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private int _streak;
    private int _epoch;
    private bool _pausedOnce;
    private DateTimeOffset? _resumeAt;

    /// <summary>YouTube sigue bloqueando después de la pausa: no se empieza ninguna pista más.</summary>
    public bool Blocked { get; private set; }

    /// <summary>Hasta cuándo dura la pausa en curso, o null si no hay.</summary>
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_gate)
            {
                if (_resumeAt is { } at && at <= _now()) _resumeAt = null;
                return _resumeAt;
            }
        }
    }

    /// <summary>Una pista empieza; lo devuelto se pasa luego a <see cref="Finished"/>.</summary>
    public int Started()
    {
        lock (_gate) return _epoch;
    }

    /// <summary>Una pista ha terminado. <paramref name="throttled"/>: ha fallado porque YouTube bloqueaba.</summary>
    public void Finished(int startedAt, bool throttled)
    {
        lock (_gate)
        {
            if (!throttled)
            {
                // Algo ha salido (o ha fallado por otra cosa): YouTube contesta, se olvida la pausa ya hecha.
                _streak = 0;
                _pausedOnce = false;
                return;
            }
            if (startedAt < _epoch || Blocked) return;
            if (++_streak < Threshold) return;

            _streak = 0;
            _epoch++;
            if (_pausedOnce) Blocked = true;
            else
            {
                _pausedOnce = true;
                _resumeAt = _now() + pause;
            }
        }
    }

    /// <summary>Si hay pausa, espera a que acabe, llamando a <paramref name="tick"/> cada segundo para la cuenta atrás.</summary>
    public async Task WaitAsync(Action tick, CancellationToken ct)
    {
        while (PausedUntil is { } until)
        {
            tick();
            var left = until - _now();
            await Task.Delay(left <= TimeSpan.Zero ? TimeSpan.Zero : left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), ct);
        }
    }
}
