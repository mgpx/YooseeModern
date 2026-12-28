using YooseeModern.Core;
using YooseeModern.Video;

static partial class WallTests
{
    private const long Minute = 60_000;

    private static readonly (string Name, Action Run)[] RecordingCases =
    [
        ("Gravações: abre o dia mais recente e suspende o ao vivo; ao sair, reabre", RecordingsSuspendLive),
        ("Gravações: minimizar pausa e restaurar não reabre o ao vivo", RecordingsWhileMinimized),
        ("Gravações: consultas vão uma por vez e só o último dia vale", QueriesAreSerial),
        ("Gravações: resposta de outra câmera é ignorada", QueriesIgnoreOtherCamera),
        ("Gravações: sem resposta no prazo vira falha e libera a fila", QueriesTimeOut),
        ("Gravações: falha sem identificador pertence à consulta em andamento", QueriesAcceptBlankFailure),
        ("Gravações: cartão ausente não é erro", EmptyCard),
        ("Gravações: arquivos seguidos formam um trecho", JoinsSpans),
        ("Gravações: tocar em um intervalo vazio vai para a próxima", PlaysNextInGap),
        ("Gravações: com o vídeo andando, salta sem reconectar", SeeksWhilePlaying),
        ("Gravações: velocidade é seguida de um salto para o ponto atual", SpeedNeedsSeek),
        ("Gravações: pausar, continuar e voltar 10 segundos entre trechos", PauseAndSkip),
        ("Gravações: imagens param no fim ou no meio", StallMeansEndOrFailure),
        ("Gravações: avanço rápido congelado reabre e, se insistir, volta a 1x", FastStallRecovers),
        ("Gravações: sessão encerrada fecha tudo", ReplacedSessionClosesRecordings),
        ("Gravações: aviso atrasado de um vídeo fechado é ignorado", LateStatusIsIgnored),
        ("Linha do tempo: aproxima no ponto e respeita os limites do dia", TimelineZooms),
        ("Linha do tempo: acompanha o vídeo sem puxar de volta quem foi olhar outro horário", TimelineFollows),
        ("Movimentos: continua pelo horário, sem repetir alarmes", MotionsPageByTime),
        ("Movimentos: resposta antes do número do pedido é aceita", MotionsAcceptEarlyAnswer),
        ("Movimentos: trocar de dia descarta a resposta anterior", MotionsFollowDay),
        ("Movimentos: falha, dados vazios e demora não afetam as gravações", MotionsMayFail),
        ("Movimentos: dia antigo usa só o cartão", OldDayUsesCard),
        ("Movimentos: junta servidor e cartão sem repetir", MotionsMergeCard),
        ("Movimentos: toca 3 segundos antes; anterior e próximo", MotionNavigation),
        ("Movimentos: vídeo que começa 20 segundos antes não repete o movimento", MotionStartsEarly),
        ("Movimentos: sem gravação, mostra o alarme e não toca outro trecho", UnrecordedMotion),
    ];

    private static TimeWindow Day()
    {
        var window = new TimeWindow();
        window.SetDay(0, 1440 * Minute);
        return window;
    }

    private static void TimelineZooms()
    {
        var window = Day();
        window.Zoom(4, 480 * Minute);
        Check(window.Length == 360 * Minute && window.From == 360 * Minute, "o ponto saiu do lugar: " + window.From / Minute);
        window.SetDay(0, 1440 * Minute);
        Check(!window.IsWholeDay, "perdeu a aproximação ao atualizar o mesmo dia");
        window.Zoom(1000, 480 * Minute);
        Check(window.IsClosest && window.Length == 10 * Minute && window.Contains(480 * Minute), "limite de aproximação");
        Check(window.Step(1000) == Minute && window.Step(300) == 5 * Minute, "horários muito juntos");
        window.MoveTo(-99 * Minute);
        Check(window.From == 0, "passou do começo");
        window.MoveTo(9999 * Minute);
        Check(window.To == 1440 * Minute, "passou do fim");
        window.Zoom(0.0001, 1439 * Minute);
        Check(window.IsWholeDay && window.From == 0 && window.Step(1184) == 120 * Minute, "não voltou ao dia inteiro");
        window.Zoom(4, 0);
        window.SetDay(1440 * Minute, 2880 * Minute);
        Check(window.IsWholeDay && window.From == 1440 * Minute, "outro dia não abriu inteiro");
    }

    private static void TimelineFollows()
    {
        var window = Day();
        window.Zoom(24, 90 * Minute);
        var end = window.To;
        window.Follow(end - 1000);
        Check(window.To == end, "moveu sem precisar");
        window.Follow(end + 1000);
        Check(window.Contains(end + 1000) && window.From > end - 10 * Minute, "não acompanhou");
        window.MoveTo(1000 * Minute);
        window.Follow(end + 2000);
        Check(window.From == 1000 * Minute, "puxou de volta");
        window.Follow(500 * Minute);
        Check(window.From == 470 * Minute, "não foi ao salto");
        window.Follow(null);
        Check(window.From == 470 * Minute, "moveu sem vídeo");
    }

    private static string Alarms(bool last, params long[] starts) => System.Text.Json.JsonSerializer.Serialize(new
    {
        code = 0,
        data = new
        {
            imgUrlPrefix = "https://fotos/", pageEnd = last,
            list = starts.Select(start => new { alarmId = "a" + start, startTime = start / 1000, endTime = start / 1000 + 8, firstAlarmType = 1, imgUrlSuffix = "x.jpg" })
        }
    });

    private static void Answer(Rig rig, string text, int request = 0)
    {
        rig.Backend.Service!((uint)(request == 0 ? rig.Backend.Sent.Count : request), false, text);
        rig.Settle();
    }

    private static long Field(string message, string name) =>
        System.Text.Json.JsonDocument.Parse(message).RootElement.GetProperty("data").GetProperty(name).GetInt64();

    private static void MotionsPageByTime()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        Check(rig.Backend.Sent.Count == 1 && Field(rig.Backend.Sent[0], "startTime") == playback.DayRange(playback.Day).Start / 1000, "primeiro pedido errado");
        Answer(rig, Alarms(false, Noon + 5 * Minute, Noon + 2 * Minute));
        Check(rig.Backend.Sent.Count == 2 && Field(rig.Backend.Sent[1], "endTime") == (Noon + 2 * Minute) / 1000, "não continuou pelo horário");
        Answer(rig, Alarms(true, Noon + 2 * Minute, Noon + 1000));
        Check(playback.MotionState == MotionState.Ready && rig.Backend.Sent.Count == 2, "não terminou");
        Same($"{Noon + 1000},{Noon + 2 * Minute},{Noon + 5 * Minute},{Noon + 10 * Minute}", string.Join(",", playback.Motions.Select(item => item.Start)));
        Same("https://fotos/x.jpg", playback.Motions[0].Photo!);
    }

    private static void MotionsAcceptEarlyAnswer()
    {
        using var rig = new Rig("1", "2");
        rig.Backend.Immediate = Alarms(true, Noon + 1000);
        var playback = OpenToday(rig, Two);
        Check(playback.MotionState == MotionState.Ready && playback.Motions[0].Photo is not null, "perdeu a resposta");
    }

    private static void MotionsFollowDay()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        playback.SelectDay(playback.Today.AddDays(-1));
        rig.Settle();
        Check(rig.Backend.Sent.Count == 2, "não pediu o novo dia");
        Answer(rig, Alarms(true, Noon), 1);
        Check(playback.MotionState == MotionState.Loading && playback.Motions.Count == 0, "usou a resposta do dia anterior");
    }

    private static void MotionsMayFail()
    {
        foreach (var bad in new[] { "", "{}", "{\"code\":0,\"data\":null}", "{\"code\":10,\"data\":{}}", "{\"code\":0,\"data\":{\"pageEnd\":true,\"list\":[{}]}}" })
        {
            using var rig = new Rig("1", "2");
            var playback = OpenToday(rig, Two);
            Answer(rig, bad);
            Check(playback.MotionState == MotionState.Failed && playback.Motions.Count == 2, "falha tratada errado: " + bad);
            Play(rig, playback, Noon);
            Check(playback.State == PlaybackState.Playing, "a falha impediu a reprodução");
        }
        var clock = new FakeTime();
        using var worker = new VideoWorker();
        var answers = new List<string>();
        var motions = new MotionEvents(new FakeBackend(), worker, action => { lock (clock) action(); }, clock);
        motions.Ask(1, 7, 0, 1000, events => answers.Add((events is null).ToString()));
        clock.Now += TimeSpan.FromSeconds(11);
        lock (clock) motions.Tick();
        Same("True", string.Join(",", answers));
    }

    private static void OldDayUsesCard()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var sent = rig.Backend.Sent.Count;
        playback.SelectDay(playback.Today.AddDays(-8));
        rig.Settle();
        var (start, _) = playback.DayRange(playback.Day);
        // A consulta anterior já terminou: esta resposta é do dia antigo.
        rig.Backend.Files!(new(false, "1", [new(start + 1000, start + Minute, "alarm"), new(start + 5 * Minute, start + 6 * Minute, "allday")]));
        rig.Settle();
        Check(rig.Backend.Sent.Count == sent && playback is { MotionState: MotionState.Expired, Motions.Count: 1 }, "não usou o cartão");
    }

    private static void MotionsMergeCard()
    {
        var motions = PlaybackController.FindMotions(
            [new("a", 100_000, 108_000, 1, null), new("b", 500_000, 508_000, 1, null)],
            [new(105_000, 160_000, "alarm"), new(300_000, 330_000, "alarm"), new(600_000, 700_000, "allday")]);
        Same("100000 True,300000 True,500000 False", string.Join(",", motions.Select(item => $"{item.Start} {item.Recorded}")));
    }

    private static void MotionNavigation()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, new Recording(Noon, Noon + 60 * Minute, "allday"));
        Answer(rig, Alarms(true, Noon + 5 * Minute, Noon + 20 * Minute, Noon + 40 * Minute));
        playback.PlayMotion(playback.NextMotion!);
        rig.Settle();
        var stream = rig.Backend.Playbacks.Last();
        Same($"start {Noon} {Noon + 5 * Minute - 3000}", stream.Calls[0]);
        stream.Status(5);
        rig.Settle();
        Check(playback.NextMotion!.Start == Noon + 20 * Minute && playback.PreviousMotion is null, "vizinhos do primeiro");
        playback.PlayMotion(playback.NextMotion);
        rig.Settle();
        Check(playback.NextMotion!.Start == Noon + 40 * Minute && playback.PreviousMotion!.Start == Noon + 5 * Minute, "vizinhos do segundo");
        playback.PlayFrom(Noon + 30 * Minute);
        rig.Settle();
        Check(playback.PreviousMotion!.Start == Noon + 20 * Minute, "anterior depois de um salto");
    }

    private static void MotionStartsEarly()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, new Recording(Noon, Noon + 5 * Minute, "allday"), new Recording(Noon + 5 * Minute, Noon + 9 * Minute, "allday"));
        Answer(rig, Alarms(true, Noon + 2 * Minute, Noon + 5 * Minute + 2000, Noon + 8 * Minute));
        playback.PlayMotion(playback.Motions[0]);
        rig.Settle();
        var stream = rig.Backend.Playbacks.Last();
        stream.Status(5);
        stream.Time(Noon + 2 * Minute - 23_000);
        rig.Settle();
        Check(playback.NextMotion == playback.Motions[1] && playback.CurrentMotion == playback.Motions[0] && playback.PreviousMotion is null, "repetiu o movimento");
        playback.PlayMotion(playback.NextMotion!);
        rig.Settle();
        Same($"seek {Noon + 5 * Minute} {Noon + 5 * Minute}", stream.Calls[^1]);
        stream.Status(5);
        rig.Settle();
        stream.Time(Noon + 6 * Minute);
        Check(playback.PreviousMotion == playback.Motions[1] && playback.NextMotion == playback.Motions[2] && playback.CurrentMotion is null, "depois do movimento");
    }

    private static void UnrecordedMotion()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        Answer(rig, Alarms(true, Noon + 5 * Minute));
        var stream = Play(rig, playback, Noon);
        var motion = playback.Motions.Single(item => !item.Recorded);
        playback.PlayMotion(motion);
        rig.Settle();
        Check(playback.State == PlaybackState.Idle && playback.Unrecorded == motion && stream.Disposed && rig.Backend.Playbacks.Count == 1, "tocou outro trecho");
        Check(playback.NextMotion!.Start == Noon + 10 * Minute && playback.PreviousMotion!.Start == Noon, "vizinhos");
        playback.PlayMotion(playback.NextMotion);
        Check(playback.Unrecorded is null, "o aviso continuou");
    }

    private static long Noon => new DateTimeOffset(DateTime.Today.AddHours(12)).ToUnixTimeMilliseconds();
    private static long Utc(DateTime day) => new DateTimeOffset(DateTime.SpecifyKind(day.Date, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    private static Recording[] Two => [new(Noon, Noon + Minute, "alarm"), new(Noon + 10 * Minute, Noon + 11 * Minute, "alarm")];

    /// <summary>Abre as gravações da câmera 1 com os arquivos dados no dia de hoje.</summary>
    private static PlaybackController OpenToday(Rig rig, params Recording[] files)
    {
        rig.Live("1", "2");
        var playback = rig.Wall.OpenRecordings() ?? throw new Exception("não abriu");
        rig.Settle();
        rig.Backend.Days!(new(false, "1", [Utc(DateTime.Today)]));
        rig.Settle();
        rig.Backend.Files!(new(false, "1", files));
        rig.Settle();
        return playback;
    }

    private static FakePlayback Play(Rig rig, PlaybackController playback, long position)
    {
        playback.PlayFrom(position);
        rig.Settle();
        var stream = rig.Backend.Playbacks.Last();
        stream.Status(5);
        rig.Settle();
        return stream;
    }

    private static void RecordingsSuspendLive()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        var before = rig.Backend.Streams.Count;
        var playback = rig.Wall.OpenRecordings()!;
        rig.Settle();
        Check(rig.Backend.Streams.All(stream => stream.Disposed), "o ao vivo continuou aberto");
        rig.Backend.Days!(new(false, "1", [Utc(DateTime.Today.AddDays(-5)), Utc(DateTime.Today.AddDays(-2))]));
        rig.Settle();
        Check(playback.Day == playback.Today.AddDays(-2) && playback.Days.Count == 2, "dia inicial errado: " + playback.Day);
        rig.Wall.CloseRecordings();
        rig.Settle();
        Check(playback.State == PlaybackState.Closed && rig.Wall.Recordings is null, "não fechou");
        Check(rig.Backend.Streams.Count == before + 2, "o ao vivo não reabriu uma vez por câmera");
    }

    private static void RecordingsWhileMinimized()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var stream = Play(rig, playback, Noon);
        var live = rig.Backend.Streams.Count;
        rig.Wall.SetSuspended(true);
        rig.Settle();
        Same("start,pause", string.Join(",", stream.Calls.Select(call => call.Split(' ')[0])));
        rig.Wall.SetSuspended(false);
        rig.Settle();
        Check(rig.Backend.Streams.Count == live, "o ao vivo voltou por baixo das gravações");
        rig.Wall.CloseRecordings();
        rig.Settle();
        Check(rig.Backend.Streams.Count == live + 2, "o ao vivo não voltou ao sair");
    }

    private static void QueriesAreSerial()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var sent = rig.Backend.Requests.Count;
        for (var back = 1; back <= 3; back++) playback.SelectDay(playback.Today.AddDays(-back));
        rig.Settle();
        Check(rig.Backend.Requests.Count == sent + 1, "mandou mais de uma consulta");
        var day = playback.DayRange(playback.Today.AddDays(-1));
        rig.Backend.Files!(new(false, "1", [new(day.Start + 1, day.Start + Minute, "alarm")]));
        rig.Settle();
        Check(playback.RecordingsState == LoadState.Loading, "usou a resposta de um dia que não é mais o escolhido");
        Check(rig.Backend.Requests.Count == sent + 2, "o último dia não foi pedido");
        var last = playback.DayRange(playback.Today.AddDays(-3));
        Check(rig.Backend.Requests[^1] == $"files 1 {last.Start} {last.End}", rig.Backend.Requests[^1]);
    }

    private static void QueriesIgnoreOtherCamera()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1");
        var playback = rig.Wall.OpenRecordings()!;
        rig.Settle();
        rig.Backend.Days!(new(false, "2", [Utc(DateTime.Today)]));
        rig.Settle();
        Check(playback.DaysState == LoadState.Loading, "aceitou a resposta de outra câmera");
    }

    private static void QueriesAcceptBlankFailure()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1");
        var playback = rig.Wall.OpenRecordings()!;
        rig.Settle();
        rig.Backend.Days!(new(true, "", []));
        rig.Settle();
        Check(playback.DaysState == LoadState.Failed, "a falha não chegou");
        playback.Reload();
        rig.Settle();
        Check(playback.DaysState == LoadState.Loading && rig.Backend.Requests.Count == 2, "não tentou de novo");
    }

    private static void QueriesTimeOut()
    {
        var time = new FakeTime();
        var backend = new FakeBackend();
        using var worker = new VideoWorker();
        var queries = new RecordingQueries(backend, worker, action => { lock (time) action(); }, time);
        var answers = new List<string>();
        queries.AskDays(1, 0, 1, days => answers.Add("dias " + (days is null)));
        queries.AskRecordings(1, 0, 1, files => answers.Add("arquivos " + (files is null)));
        time.Now += TimeSpan.FromSeconds(10);
        queries.Tick();
        Check(answers.Count == 0, "desistiu antes do prazo");
        time.Now += TimeSpan.FromSeconds(6);
        queries.Tick();
        Same("dias True", string.Join(",", answers));
        Check(SpinWait.SpinUntil(() => backend.Requests.Count == 2, 2000), "a fila não andou");
        time.Now += TimeSpan.FromSeconds(16);
        queries.Tick();
        Same("dias True,arquivos True", string.Join(",", answers));
    }

    private static void EmptyCard()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1");
        var playback = rig.Wall.OpenRecordings()!;
        rig.Settle();
        rig.Backend.Days!(new(false, "1", []));
        rig.Settle();
        rig.Backend.Files!(new(false, "1", []));
        rig.Settle();
        Check(playback is { DaysState: LoadState.Ready, RecordingsState: LoadState.Ready, Recordings.Count: 0 }, "não ficou vazio");
        playback.PlayFrom(Noon);
        playback.TogglePause();
        rig.Settle();
        Check(rig.Backend.Playbacks.Count == 0, "tentou tocar sem gravação");
    }

    private static void JoinsSpans()
    {
        var spans = PlaybackController.Join([new(0, 60_000, "allday"), new(60_000, 120_000, "allday"), new(121_500, 180_000, "allday"),
            new(180_000, 190_000, "alarm"), new(300_000, 310_000, "alarm")]);
        Same("0-180000,180000-190000,300000-310000", string.Join(",", spans.Select(span => $"{span.Start}-{span.End}")));
    }

    private static void PlaysNextInGap()
    {
        using var rig = new Rig("1", "2");
        // A câmera manda do mais novo para o mais antigo.
        var playback = OpenToday(rig, Two.Reverse().ToArray());
        var stream = Play(rig, playback, Noon + 5 * Minute);
        Same($"start {Noon + 10 * Minute} {Noon + 10 * Minute}", stream.Calls[0]);
        playback.PlayFrom(Noon + 20 * Minute);
        rig.Settle();
        Check(stream.Calls.Count == 1 && rig.Backend.Playbacks.Count == 1, "tocou depois da última gravação");
    }

    private static void SeeksWhilePlaying()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var stream = Play(rig, playback, Noon + 5000);
        Same($"start {Noon} {Noon + 5000}", stream.Calls[0]);
        playback.PlayFrom(Noon + 10 * Minute + 3000);
        rig.Settle();
        Check(rig.Backend.Playbacks.Count == 1, "reconectou");
        Same($"seek {Noon + 10 * Minute} {Noon + 10 * Minute + 3000}", stream.Calls[^1]);
        Check(playback.State == PlaybackState.Loading && playback.Position == Noon + 10 * Minute + 3000, "posição durante o salto");
    }

    private static void SpeedNeedsSeek()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        playback.SetSpeed(4);
        playback.SetMuted(false);
        var stream = Play(rig, playback, Noon);
        Same("start,muted,speed,seek", string.Join(",", stream.Calls.Select(call => call.Split(' ')[0])));
        stream.Status(5);
        rig.Settle();
        Check(stream.Calls.Count == 4, "repetiu a velocidade");
        stream.Time(Noon + 30_000);
        playback.SetSpeed(1);
        rig.Settle();
        Check(stream.Disposed, "a volta a 1x não reabriu o vídeo");
        Same($"start {Noon} {Noon + 30_000}", rig.Backend.Playbacks.Last().Calls[0]);
        playback.SetSpeed(2);
        Check(playback.Speed == 1, "aceitou uma velocidade que o SDK ignora");
    }

    private static void PauseAndSkip()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var stream = Play(rig, playback, Noon + 10 * Minute);
        stream.Time(Noon + 10 * Minute + 4000);
        playback.TogglePause();
        rig.Settle();
        stream.Status(6);
        rig.Settle();
        Check(playback.State == PlaybackState.Paused && playback.Position == Noon + 10 * Minute + 4000, "não pausou no ponto");
        playback.TogglePause();
        rig.Settle();
        stream.Status(5);
        rig.Settle();
        Check(playback.State == PlaybackState.Playing && stream.Calls[^1] == "resume", "não continuou");
        playback.Skip(-10_000);
        rig.Settle();
        Same($"seek {Noon} {Noon + Minute - 10_000}", stream.Calls[^1]);
    }

    private static void StallMeansEndOrFailure()
    {
        foreach (var (at, expected) in new[] { (Noon + 11 * Minute - 1000, PlaybackState.Ended), (Noon + 2000, PlaybackState.Failed) })
            WithClock(at, (playback, backend, time, settle) =>
            {
                time.Now += TimeSpan.FromSeconds(16);
                playback.Tick();
                settle();
                Check(playback.State == expected && backend.Playbacks[0].Disposed, $"esperado {expected}, obtido {playback.State}");
            });
    }

    private static void FastStallRecovers() => WithClock(Noon + 2000, (playback, backend, time, settle) =>
    {
        playback.SetSpeed(4);
        settle();
        for (var failure = 1; failure <= 3; failure++)
        {
            time.Now += TimeSpan.FromSeconds(3);
            playback.Tick();
            settle();
            Check(backend.Playbacks.Count == failure, "reabriu cedo demais");
            time.Now += TimeSpan.FromSeconds(2);
            playback.Tick();
            settle();
            Check(backend.Playbacks.Count == failure + 1, "não reabriu");
            Same($"start {Noon} {Noon + 2000}", backend.Playbacks[^1].Calls[0]);
            backend.Playbacks[^1].Status(5);
            settle();
            Check(playback.Speed == (failure < 3 ? 4 : 1), "velocidade depois da falha " + failure);
        }
        Check(playback.State == PlaybackState.Playing && backend.Playbacks[^1].Calls.Count == 1, "não ficou tocando em 1x");
    });

    /// <summary>Uma gravação já tocando no instante dado, com relógio controlado.</summary>
    private static void WithClock(long at, Action<PlaybackController, FakeBackend, FakeTime, Action> test)
    {
        var time = new FakeTime { Now = new DateTimeOffset(DateTime.Today.AddHours(18)) };
        var backend = new FakeBackend();
        using var worker = new VideoWorker();
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        void Settle()
        {
            for (var round = 0; round < 6; round++)
            {
                using var done = new ManualResetEventSlim();
                worker.Post(done.Set);
                Check(done.Wait(2000), "a fila travou");
                while (posted.TryDequeue(out var action)) action();
            }
        }
        var queries = new RecordingQueries(backend, worker, posted.Enqueue, time);
        using var playback = new PlaybackController(new YooseeDevice("1", "Câmera", null, null, null), backend, worker, queries,
            new MotionEvents(backend, worker, posted.Enqueue, time), 7, posted.Enqueue, null, time);
        playback.Load();
        Settle();
        backend.Days!(new(false, "1", [Utc(DateTime.Today)]));
        Settle();
        backend.Files!(new(false, "1", Two));
        Settle();
        playback.PlayFrom(at);
        Settle();
        backend.Playbacks[0].Status(5);
        Settle();
        backend.Playbacks[0].Time(at);
        test(playback, backend, time, Settle);
    }

    private static void ReplacedSessionClosesRecordings()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var stream = Play(rig, playback, Noon);
        rig.Backend.Link!(ServerLink.Replaced);
        rig.Settle();
        Check(playback.State == PlaybackState.Closed && stream.Disposed && rig.Wall.Recordings is null, "as gravações continuaram abertas");
    }

    private static void LateStatusIsIgnored()
    {
        using var rig = new Rig("1", "2");
        var playback = OpenToday(rig, Two);
        var stream = Play(rig, playback, Noon);
        playback.SelectDay(playback.Today.AddDays(-1));
        rig.Settle();
        stream.Status(5);
        stream.Status(7);
        rig.Settle();
        Check(playback.State == PlaybackState.Idle && stream.Disposed && playback.Position is null, "o vídeo antigo mudou o estado: " + playback.State);
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.UtcTicks;
    }

    private sealed class FakePlayback(Action<int> status, Action<long> time) : IPlaybackStream
    {
        public Action<int> Status { get; } = status;
        public Action<long> Time { get; } = time;
        public List<string> Calls { get; } = [];
        public bool Disposed { get; private set; }
        public void Start(ulong deviceId, long fileStart, long position) => Calls.Add($"start {fileStart} {position}");
        public void Seek(long fileStart, long position) => Calls.Add($"seek {fileStart} {position}");
        public void SetSpeed(float speed) => Calls.Add("speed " + speed);
        public void Pause() => Calls.Add("pause");
        public void Resume() => Calls.Add("resume");
        public void SetMuted(bool muted) => Calls.Add("muted " + muted);
        public void Dispose() => Disposed = true;
    }
}
