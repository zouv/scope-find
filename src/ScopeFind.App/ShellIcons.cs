using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

internal readonly record struct ShellIconKey(string Extension, bool IsDirectory, bool Large)
{
    internal static ShellIconKey For(SearchEntry entry, bool large)
    {
        // The index supplies an extension without a dot. Never send a real path to the Shell (including EFUs).
        var extension = entry.Extension;
        return new(!entry.IsDirectory && IsSafe(extension) ? extension.ToLowerInvariant() : "", entry.IsDirectory, large);

        static bool IsSafe(string value)
        {
            if (value.Length is 0 or > 64) return false;
            foreach (var c in value)
                if (!char.IsLetterOrDigit(c) && c is not ('_' or '-')) return false;
            return true;
        }
    }

    internal string ProbeName => IsDirectory ? "ScopeFindIconFolder" : Extension.Length == 0 ? "ScopeFindIconFile" : "ScopeFindIconFile." + Extension;
}

/// <summary>One lazily started STA, bounded request queue and LRU of shared, frozen type icons.</summary>
internal sealed class ShellIcons(Func<ShellIconKey, BitmapSource?>? resolver = null) : IDisposable
{
    private const int QueueLimit = 96;
    private const int CacheLimit = 512;
    private readonly object sync = new();
    private readonly BlockingCollection<Work> queue = new(QueueLimit);
    private readonly Dictionary<ShellIconKey, LinkedListNode<Work>> cache = [];
    private readonly LinkedList<Work> order = [];
    private bool started;
    private volatile bool disposed;

    internal Task<BitmapSource?> GetAsync(ShellIconKey key)
    {
        lock (sync)
        {
            if (disposed) return Task.FromResult<BitmapSource?>(null);
            if (cache.TryGetValue(key, out var old))
            {
                order.Remove(old);
                order.AddLast(old);
                return old.Value.Done.Task;
            }
            if (!started)
            {
                var worker = new Thread(Run) { IsBackground = true, Name = "ScopeFind Shell type icons" };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                started = true;
            }
            var work = new Work(key);
            if (!queue.TryAdd(work)) return Task.FromResult<BitmapSource?>(null);
            if (order.Count == CacheLimit)
            {
                cache.Remove(order.First!.Value.Key);
                order.RemoveFirst();
            }
            cache.Add(key, order.AddLast(work));
            return work.Done.Task;
        }
    }

    private void Run()
    {
        var initialized = CoInitializeEx(IntPtr.Zero, 2) >= 0; // COINIT_APARTMENTTHREADED
        try
        {
            foreach (var work in queue.GetConsumingEnumerable())
            {
                BitmapSource? icon = null;
                if (!disposed && initialized)
                {
                    try
                    {
                        icon = (resolver ?? ReadShellIcon)(work.Key);
                        icon?.Freeze();
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException or NotSupportedException)
                    { icon = null; }
                }
                work.Done.TrySetResult(icon);
            }
        }
        finally { if (initialized) CoUninitialize(); queue.Dispose(); }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            // Do not wait for arbitrary Shell extensions on shutdown. Cancel queued UI waiters now.
            queue.CompleteAdding();
            foreach (var work in order) work.Done.TrySetResult(null);
            cache.Clear();
            order.Clear();
            if (!started) queue.Dispose();
        }
    }

    private static BitmapSource? ReadShellIcon(ShellIconKey key)
    {
        const uint useFileAttributes = 0x10, icon = 0x100, smallIcon = 0x1;
        var infoSize = (uint)Marshal.SizeOf<FileInfo>();
        var result = SHGetFileInfo(key.ProbeName, key.IsDirectory ? 0x10u : 0x80u, out var info, infoSize,
            icon | useFileAttributes | (key.Large ? 0 : smallIcon));
        if (info.Icon == IntPtr.Zero) return null;
        try
        {
            return result == IntPtr.Zero ? null : Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally { _ = DestroyIcon(info.Icon); }
    }

    private sealed record Work(ShellIconKey Key)
    {
        internal TaskCompletionSource<BitmapSource?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out FileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
