using System.Collections.Concurrent;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

/// <summary>
/// Decodes material base textures on worker threads and hands the RGBA images back to the main thread, which uploads a
/// bounded number per frame to the GPU. This keeps the editor responsive while map textures stream in after an import.
/// </summary>
public sealed class TexturePrefetcher : IDisposable
{
    public sealed class Result
    {
        public string Key = "";
        public int Epoch;
        public int Width;
        public int Height;
        public byte[]? Rgba;
    }

    private readonly record struct Job(string Key, string Id, VirtualFileSystem Vfs, int CallerEpoch, int Generation);

    /// <summary>Upper bound of decoded images waiting for a GPU upload; caps the memory this pipeline can hold (RGBA bytes).</summary>
    private const int MaxFinished = 16;

    private readonly ConcurrentQueue<Job> _queue = new();
    private readonly ConcurrentQueue<Result> _done = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread[] _workers;
    private int _outstanding;
    private int _epoch;
    private bool _disposed;

    public TexturePrefetcher()
    {
        int count = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
        _workers = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            _workers[i] = new Thread(WorkerLoop) { IsBackground = true, Name = "SboxForge texture decode " + i };
            _workers[i].Start();
        }
    }

    /// <summary>Number of queued or still-decoding textures.</summary>
    public int Outstanding => Volatile.Read(ref _outstanding);

    /// <summary>Drops every queued and decoded result (call when the document or the VFS changed).</summary>
    public void Reset()
    {
        Interlocked.Increment(ref _epoch);
        while (_queue.TryDequeue(out _)) { }
        while (_done.TryDequeue(out _)) { }
    }

    /// <summary>Queues a material for background decoding. The result is handed back through <see cref="TryTake"/>.</summary>
    public void Enqueue(string key, string id, VirtualFileSystem vfs, int callerEpoch)
    {
        if (_disposed) return;
        Interlocked.Increment(ref _outstanding);
        _queue.Enqueue(new Job(key, id, vfs, callerEpoch, Volatile.Read(ref _epoch)));
        _signal.Release();
    }

    public bool TryTake(out Result result) => _done.TryDequeue(out result!);

    private void WorkerLoop()
    {
        while (true)
        {
            try { _signal.Wait(_cts.Token); } catch (OperationCanceledException) { return; }
            while (_queue.TryDequeue(out Job job))
            {
                var result = new Result { Key = job.Key, Epoch = job.CallerEpoch };
                try
                {
                    if (job.Generation == Volatile.Read(ref _epoch))
                    {
                        var image = EditorServices.LoadMaterialRgba(job.Vfs, job.Id);
                        if (image != null)
                        {
                            result.Width = image.Value.Width;
                            result.Height = image.Value.Height;
                            result.Rgba = image.Value.Rgba;
                        }
                    }
                }
                catch
                {
                    // A stale VFS (the document changed while decoding) or a broken asset simply yields no texture.
                }
                // Backpressure: pause when the main thread has not uploaded the finished images yet.
                while (_done.Count >= MaxFinished && !_cts.IsCancellationRequested) Thread.Sleep(1);
                _done.Enqueue(result);
                Interlocked.Decrement(ref _outstanding);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _signal.Release(); } catch (ObjectDisposedException) { }
        foreach (var worker in _workers) worker.Join(250);
        _cts.Dispose();
        _signal.Dispose();
    }
}
