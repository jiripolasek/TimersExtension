// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace JPSoftworks.TimersExtension.Services;

public sealed partial class JsonStorageService<T> : IStorageService<T>, IDisposable
{
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    private readonly string _filePath;
    private readonly Action<string>? _onSaveFailed;
    private readonly string _backupFilePath;
    private readonly string _tempFilePath;
    private readonly JsonTypeInfo<T[]> _typeInfo;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly Lock _persistGate = new();
    private Task _persistTask = Task.CompletedTask;
    private volatile Task? _readOnlyFailure;
    private bool _preserveBackupOnNextSave;
    private bool _disposed;

    internal bool IsReadOnly => this._readOnlyFailure is not null;

    public JsonStorageService(string filePath, JsonTypeInfo<T[]> typeInfo, Action<string>? onSaveFailed = null)
    {
        this._filePath = filePath;
        this._onSaveFailed = onSaveFailed;
        this._backupFilePath = $"{filePath}.bak";
        this._tempFilePath = $"{filePath}.tmp";
        this._typeInfo = typeInfo;

        var directory = Path.GetDirectoryName(filePath);
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this.MarkReadOnly(filePath, ex);
        }
    }

    public IReadOnlyList<T> Load()
    {
        ObjectDisposedException.ThrowIf(this._disposed, this);
        this._mutex.Wait();
        try
        {
            var items = this.TryLoad(this._filePath);
            if (items is null && this.TryLoad(this._backupFilePath) is { } backup)
            {
                this._preserveBackupOnNextSave = true;
                return backup;
            }

            return items ?? [];
        }
        finally
        {
            this._mutex.Release();
        }
    }

    public Task Save(IReadOnlyList<T> items)
    {
        ObjectDisposedException.ThrowIf(this._disposed, this);
        if (this._readOnlyFailure is { } failure)
        {
            return failure;
        }

        T[] snapshot;
        if (items is T[] array)
        {
            snapshot = new T[array.Length];
            array.CopyTo(snapshot, 0);
        }
        else
        {
            snapshot = [.. items];
        }

        return this.EnqueuePersist(snapshot);
    }

    private Task EnqueuePersist(T[] snapshot)
    {
        lock (this._persistGate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            this._persistTask = this._persistTask
                .ContinueWith(
                    async t =>
                    {
                        _ = t.Exception;
                        try
                        {
                            await this.WriteWithLockAsync(snapshot).ConfigureAwait(false);
                        }
                        catch (Exception) when (!t.IsFaulted && this._onSaveFailed is not null)
                        {
                            // Report the first failure until a later snapshot saves successfully.
                            NotificationQueue.InvokeSafely(() => this._onSaveFailed(Path.GetFileName(this._filePath)));
                            throw;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default)
                .Unwrap();

            _ = this._persistTask.ContinueWith(
                task => Trace.TraceError("Failed to save '{0}': {1}", this._filePath,
                    task.Exception!.GetBaseException()),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
            return this._persistTask;
        }
    }

    private async Task WriteWithLockAsync(T[] value)
    {
        await this._mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (this._readOnlyFailure is { } failure)
            {
                await failure.ConfigureAwait(false);
                return;
            }

            try
            {
                await using (var stream = File.Create(this._tempFilePath))
                {
                    await JsonSerializer.SerializeAsync(stream, value, this._typeInfo).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }

                if (File.Exists(this._filePath))
                {
                    var backupPath = this._preserveBackupOnNextSave ? null : this._backupFilePath;
                    File.Replace(this._tempFilePath, this._filePath, backupPath, true);
                }
                else
                {
                    File.Move(this._tempFilePath, this._filePath);
                }

                this._preserveBackupOnNextSave = false;
            }
            finally
            {
                if (File.Exists(this._tempFilePath))
                {
                    File.Delete(this._tempFilePath);
                }
            }
        }
        finally
        {
            this._mutex.Release();
        }
    }

    private T[]? TryLoad(string path)
    {
        try
        {
            using var stream = OpenReadWithRetry(path);
            return JsonSerializer.Deserialize(stream, this._typeInfo);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this.MarkReadOnly(path, ex);
            return null;
        }
    }

    private void MarkReadOnly(string path, Exception exception)
    {
        // The caller may still hold backup data after the primary file becomes readable again.
        var failure = Task.FromException(new IOException($"Storage is read-only for '{path}'.", exception));
        _ = failure.Exception;
        this._readOnlyFailure = failure;
        Trace.TraceError("Storage is read-only for this session after an error accessing '{0}': {1}", path, exception);
    }

    private static FileStream OpenReadWithRetry(string path)
    {
        try
        {
            return File.OpenRead(path);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is SharingViolation or LockViolation)
        {
            // A backup or sync tool can briefly hold the primary file during startup.
            Thread.Sleep(100);
            return File.OpenRead(path);
        }
    }

    public void Dispose()
    {
        Task persistTask;
        lock (this._persistGate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            persistTask = this._persistTask;
        }

        try
        {
            persistTask.GetAwaiter().GetResult();
        }
        finally
        {
            this._mutex.Dispose();
        }
    }
}