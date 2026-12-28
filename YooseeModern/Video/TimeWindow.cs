namespace YooseeModern.Video;

/// <summary>Parte do dia que a linha do tempo mostra. Tempos em milissegundos desde 1970.</summary>
public sealed class TimeWindow
{
    private const long Minute = 60_000;
    private const long Shortest = 10 * Minute;
    /// <summary>Uma mudança maior do que esta é um salto, e não o vídeo andando.</summary>
    private const long Jump = 10_000;
    private static readonly long[] Steps = [Minute, 2 * Minute, 5 * Minute, 10 * Minute, 15 * Minute, 30 * Minute, 60 * Minute, 120 * Minute, 240 * Minute];
    private long _dayStart, _dayEnd;
    private long? _position;

    public long From { get; private set; }
    public long To { get; private set; }
    public long Length => To - From;
    public bool IsWholeDay => Length >= _dayEnd - _dayStart;
    public bool IsClosest => Length <= Shortest;
    /// <summary>Início e fim da parte visível, como frações do dia.</summary>
    public (double From, double To) Share => _dayEnd <= _dayStart ? (0, 1)
        : ((double)(From - _dayStart) / (_dayEnd - _dayStart), (double)(To - _dayStart) / (_dayEnd - _dayStart));

    /// <summary>Um dia novo aparece inteiro; o mesmo dia mantém a aproximação.</summary>
    public void SetDay(long start, long end)
    {
        if (_dayStart == start && _dayEnd == end)
            return;
        (_dayStart, _dayEnd, _position) = (start, end, null);
        ShowDay();
    }

    public void ShowDay() => (From, To) = (_dayStart, _dayEnd);

    /// <param name="factor">Maior que 1 aproxima.</param>
    /// <param name="anchor">Instante que fica no mesmo lugar da tela.</param>
    public void Zoom(double factor, long anchor)
    {
        if (_dayEnd <= _dayStart)
            return;
        var length = (long)Math.Clamp(Length / factor, Math.Min(Shortest, _dayEnd - _dayStart), _dayEnd - _dayStart);
        var share = Math.Clamp((double)(anchor - From) / Length, 0, 1);
        Place(anchor - (long)(share * length), length);
    }

    public void MoveTo(long from) => Place(from, Length);

    /// <summary>Acompanha o vídeo, sem trazer de volta quem foi olhar outra parte do dia.</summary>
    public void Follow(long? position)
    {
        var before = _position;
        _position = position;
        if (position is not { } now || Contains(now) || now < _dayStart || now >= _dayEnd)
            return;
        if (before is not { } last || Math.Abs(now - last) > Jump)
            Place(now - Length / 2, Length);
        else if (Contains(last))
            Place(now - Length / 10, Length);
    }

    public bool Contains(long time) => time >= From && time < To;

    /// <summary>Intervalo entre os horários escritos, para que não se encostem.</summary>
    public long Step(double width) => Steps.FirstOrDefault(step => step * width / Length >= 75, Steps[^1]);

    private void Place(long from, long length)
    {
        From = Math.Clamp(from, _dayStart, _dayEnd - length);
        To = From + length;
    }
}
