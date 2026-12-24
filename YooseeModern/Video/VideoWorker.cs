using System.Collections.Concurrent;

namespace YooseeModern.Video;

/// <summary>Executa as chamadas ao SDK em ordem, uma por vez, fora da thread da interface.</summary>
public sealed class VideoWorker : IDisposable
{
    private readonly BlockingCollection<Action> _actions = [];
    private readonly Thread _thread;

    /// <summary>O que está em andamento, para o log.</summary>
    public string CurrentStep { get; set; } = "nenhuma";

    public VideoWorker()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Vídeo" };
        _thread.Start();
    }

    /// <summary>Enfileira uma chamada; falhas vão para <paramref name="onError"/>, na thread de vídeo.</summary>
    public void Post(Action action, Action<Exception>? onError = null)
    {
        if (_actions.IsAddingCompleted)
            return;
        _actions.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                onError?.Invoke(exception);
            }
        });
    }

    /// <summary>Espera o que já foi enfileirado, até o prazo.</summary>
    public bool Finish(TimeSpan timeout)
    {
        _actions.CompleteAdding();
        return _thread.Join(timeout);
    }

    private void Run()
    {
        foreach (var action in _actions.GetConsumingEnumerable())
            action();
    }

    public void Dispose() => Finish(TimeSpan.FromSeconds(5));
}
