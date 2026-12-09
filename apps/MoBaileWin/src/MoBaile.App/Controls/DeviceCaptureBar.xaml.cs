using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace MoBaile.App.Controls;

/// <summary>
/// Gravar a tela (recording.*) e escutar os toques (passive.*) do Android. A mesma
/// barra no Espelho e na Tela do aparelho; o estado é um só (os view models do app).
/// </summary>
public sealed partial class DeviceCaptureBar : UserControl
{
    private ScreenRecordingViewModel? _recording;
    private PassiveListenViewModel? _passive;
    private DispatcherQueueTimer? _timer;

    public DeviceCaptureBar()
    {
        InitializeComponent();
        Unloaded += (_, _) => Detach();
    }

    /// <summary>Liga a barra aos view models (a tela chama ao entrar).</summary>
    public void Attach(ScreenRecordingViewModel recording, PassiveListenViewModel passive)
    {
        Detach();
        _recording = recording;
        _passive = passive;
        recording.PropertyChanged += Recording_PropertyChanged;
        passive.PropertyChanged += Passive_PropertyChanged;
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => _recording?.Tick();
        _timer.Start();
        _ = recording.RefreshAsync();
        UpdateRecording();
        UpdatePassive();
    }

    private void Detach()
    {
        _timer?.Stop();
        _timer = null;
        if (_recording is not null)
        {
            _recording.PropertyChanged -= Recording_PropertyChanged;
        }

        if (_passive is not null)
        {
            _passive.PropertyChanged -= Passive_PropertyChanged;
        }

        _recording = null;
        _passive = null;
    }

    private void Recording_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateRecording();

    private void Passive_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdatePassive();

    private void UpdateRecording()
    {
        if (_recording is not { } r)
        {
            return;
        }

        var recording = r.IsRecording;
        RecordLabel.Text = recording ? "Parar" : "Gravar tela";
        RecordIcon.Glyph = recording ? "" : "";
        RecordButton.IsEnabled = recording ? r.StopCommand.CanExecute(null) : r.CanStart;
        AutomationProperties_SetName(RecordButton, recording ? "Parar a gravação" : "Gravar a tela");
        ElapsedText.Text = r.ElapsedText;
        ElapsedText.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        RecordStatus.Text = r.HasError ? r.Error
            : recording ? "Gravando a tela do aparelho."
            : r.UnavailableReason ?? (r.SavedLine is { } saved ? $"Vídeo salvo: {saved}" : "O vídeo vai para Documentos\\Mo baile\\Gravações.");
        OpenVideoButton.Visibility = !recording && r.HasSaved ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderButton.Visibility = OpenVideoButton.Visibility;
    }

    private void UpdatePassive()
    {
        if (_passive is not { } p)
        {
            return;
        }

        PassiveToggle.IsChecked = p.IsListening;
        PassiveToggle.IsEnabled = p.IsListening || p.CanStart;
        PassiveStatus.Text = p.HasError ? p.Error : p.UnavailableReason ?? p.Status ?? "Cada toque feito direto no aparelho vira passo do Page Object.";
    }

    private static void AutomationProperties_SetName(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recording is not { } r)
        {
            return;
        }

        if (r.IsRecording)
        {
            await r.StopAsync();
        }
        else
        {
            await r.StartAsync();
        }
    }

    private async void Passive_Click(object sender, RoutedEventArgs e)
    {
        if (_passive is not { } p)
        {
            return;
        }

        if (p.IsListening)
        {
            await p.StopAsync();
        }
        else
        {
            await p.StartAsync();
        }

        UpdatePassive();
    }

    private void OpenVideo_Click(object sender, RoutedEventArgs e) => Shell.Open(_recording?.SavedPath);

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(_recording?.SavedFolder);
}
