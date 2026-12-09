using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Services;

/// <summary>
/// Prende a janela do scrcpy (outro processo) como filha da janela principal,
/// em cima da área <see cref="Placeholder"/> da página. O scrcpy já sobe sem
/// borda e fora da tela; aqui ele vira WS_CHILD, sem moldura nem barra de
/// tarefas, e acompanha o tamanho e a posição da área (redimensionar, DPI,
/// tela cheia, painel de navegação).
/// </summary>
internal sealed partial class EmbeddedWindowHost : IEmbeddedWindowHost
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_VISIBLE = 0x10000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_CLIPSIBLINGS = 0x04000000L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private readonly IntPtr _parent;
    private IntPtr _child;
    private bool _visible = true;
    private (int X, int Y, int W, int H) _lastRect = (-1, -1, -1, -1);

    public EmbeddedWindowHost(IntPtr parent)
    {
        _parent = parent;
    }

    /// <summary>A área da página que o scrcpy cobre.</summary>
    public FrameworkElement? Placeholder { get; set; }

    public bool IsAttached => _child != IntPtr.Zero && IsWindow(_child);

    public async Task<bool> AttachAsync(string windowTitle, int processId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Detach();
        var deadline = DateTime.UtcNow + timeout;
        IntPtr found = IntPtr.Zero;
        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            // FindWindowW pelo título não acha a janela SDL do scrcpy (conferido
            // em 08/12 com o scrcpy 5.0.1); percorrer as janelas e comparar
            // título e processo acha.
            // Primeiro só do processo que o motor subiu; na segunda metade do
            // prazo, o título (único) basta, para o caso de o scrcpy vir por um atalho.
            var halfway = DateTime.UtcNow > deadline - (timeout / 2);
            var hwnd = FindTopLevel(windowTitle, halfway ? 0 : processId);
            if (hwnd != IntPtr.Zero)
            {
                found = hwnd;
                break;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }

        if (found == IntPtr.Zero)
        {
            AppLog.Write($"Janela do scrcpy não encontrada em {timeout.TotalSeconds:0} s: título '{windowTitle}', pid {processId}, " +
                         $"{CountWindowsOf(processId)} janela(s) desse processo.");
            return false;
        }

        Embed(found);
        AppLog.Write($"scrcpy preso na janela (hwnd 0x{found.ToInt64():X}, pid {processId}).");
        return true;
    }

    public async Task<bool> AttachToProcessAsync(int processId, string? preferredTitle, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Detach();
        var deadline = DateTime.UtcNow + timeout;
        var found = IntPtr.Zero;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A janela de vídeo pelo título ("Direct3D11 renderer" no UxPlay); na
            // segunda metade do prazo, qualquer janela visível do processo (a maior).
            if (!string.IsNullOrEmpty(preferredTitle))
            {
                found = FindTopLevel(preferredTitle, processId);
                if (found != IntPtr.Zero && !IsWindowVisible(found))
                {
                    found = IntPtr.Zero;
                }
            }

            if (found == IntPtr.Zero && (string.IsNullOrEmpty(preferredTitle) || DateTime.UtcNow > deadline - (timeout / 2)))
            {
                found = FindLargestVisible(processId);
            }
            if (found != IntPtr.Zero)
            {
                break;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }

        if (found == IntPtr.Zero)
        {
            AppLog.Write($"Janela do processo {processId} não apareceu em {timeout.TotalSeconds:0} s ({CountWindowsOf(processId)} janela(s), nenhuma visível).");
            return false;
        }

        Embed(found);
        AppLog.Write($"Janela do processo {processId} presa (hwnd 0x{found.ToInt64():X}).");
        return true;
    }

    private void Embed(IntPtr found)
    {
        var style = GetWindowLongPtrW(found, GWL_STYLE).ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS;
        SetWindowLongPtrW(found, GWL_STYLE, new IntPtr(style));
        var ex = GetWindowLongPtrW(found, GWL_EXSTYLE).ToInt64();
        ex &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST | WS_EX_TOOLWINDOW);
        SetWindowLongPtrW(found, GWL_EXSTYLE, new IntPtr(ex));
        SetParent(found, _parent);
        _child = found;
        _lastRect = (-1, -1, -1, -1);
        UpdateBounds(force: true);
    }

    /// <summary>A maior janela de topo visível do processo (o receptor AirPlay não tem título fixo).</summary>
    private static IntPtr FindLargestVisible(int processId)
    {
        var best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindowsProc callback = (hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != (uint)processId || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var rect))
            {
                return true;
            }

            long area = (long)Math.Max(0, rect.Right - rect.Left) * Math.Max(0, rect.Bottom - rect.Top);
            if (area > bestArea)
            {
                bestArea = area;
                best = hwnd;
            }

            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return best;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    public void Detach()
    {
        if (_child != IntPtr.Zero && IsWindow(_child))
        {
            ShowWindow(_child, SW_HIDE);
        }

        _child = IntPtr.Zero;
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (!IsAttached)
        {
            return;
        }

        if (visible)
        {
            UpdateBounds(force: true);
        }
        else
        {
            ShowWindow(_child, SW_HIDE);
        }
    }

    /// <summary>Recalcula a área em pixels físicos, relativa à área cliente da janela principal.</summary>
    public void UpdateBounds(bool force = false)
    {
        if (!IsAttached || Placeholder is not { XamlRoot: { } root } area || area.ActualWidth < 1 || area.ActualHeight < 1)
        {
            return;
        }

        var scale = root.RasterizationScale;
        var origin = area.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var rect = ((int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale),
            (int)Math.Round(area.ActualWidth * scale), (int)Math.Round(area.ActualHeight * scale));
        if (!force && rect == _lastRect)
        {
            return;
        }

        _lastRect = rect;
        var flags = SWP_NOACTIVATE | SWP_FRAMECHANGED | (_visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW);
        SetWindowPos(_child, HWND_TOP, rect.Item1, rect.Item2, rect.Item3, rect.Item4, flags);
        if (_visible)
        {
            ShowWindow(_child, SW_SHOWNA);
        }
    }

    /// <summary>Janela de topo com este título exato e deste processo (qualquer processo se <paramref name="processId"/> ≤ 0).</summary>
    private static IntPtr FindTopLevel(string title, int processId)
    {
        var found = IntPtr.Zero;
        var buffer = new char[512];
        EnumWindowsProc callback = (hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (processId > 0 && pid != (uint)processId)
            {
                return true;
            }

            var length = GetWindowTextW(hwnd, buffer, buffer.Length);
            if (length > 0 && new ReadOnlySpan<char>(buffer, 0, length).SequenceEqual(title))
            {
                found = hwnd;
                return false;
            }

            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found;
    }

    private static int CountWindowsOf(int processId)
    {
        var count = 0;
        EnumWindowsProc callback = (hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)processId)
            {
                count++;
            }

            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return count;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, [Out] char[] text, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetParent(IntPtr child, IntPtr parent);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(IntPtr hwnd);
}
