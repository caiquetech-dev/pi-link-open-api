using System.Net;
using System.Security.Authentication;
using System.Text;
using PiLink;

namespace Scope;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new ScopeWindow());
    }
}

internal sealed class ScopeWindow : Form
{
    readonly Plot adc = new(false), fft = new(true);
    readonly Label status = new() { AutoSize = true, ForeColor = Theme.Mint, Padding = new(0, 6, 0, 6) };
    readonly ComboBox devices = new() { Width = 315, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox profile = new() { Width = 235, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox pairing = new() { PlaceholderText = "Paste private pairing text", Width = 335, UseSystemPasswordChar = true, MaxLength = 8192 };
    readonly System.Windows.Forms.Timer demo = new() { Interval = 130 };
    readonly Panel display = new() { Dock = DockStyle.Fill };
    readonly PictureBox preview = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    readonly ListView history = new()
    {
        View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, BackColor = Theme.Panel,
        ForeColor = Color.White, BorderStyle = BorderStyle.None
    };
    readonly List<string> rows = [];
    readonly TableLayoutPanel plots = new() { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
    readonly Button freeze, zoom;
    CancellationTokenSource? source;
    int[] samples = [];
    int? sampleRate;
    bool frozen, closeUp = true;
    int step;

    public ScopeWindow()
    {
        Text = "PI-Link Scope    /    Developer sample";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Base;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10.5f);
        ClientSize = new Size(1100, 840);
        MinimumSize = new Size(950, 670);
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new(22, 14, 22, 16)
        };
        shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(shell);
        FlowLayoutPanel Bar()
        {
            var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            shell.RowStyles.Add(new(SizeType.AutoSize));
            shell.Controls.Add(panel);
            return panel;
        }
        Button ActionButton(FlowLayoutPanel bar, string label, Action action)
        {
            var button = new Button
            {
                Text = label, AutoSize = true, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Grid, ForeColor = Color.White, Padding = new(7, 2, 7, 2),
                Cursor = Cursors.Hand, Margin = new Padding(3, 1, 5, 3)
            };
            button.FlatAppearance.BorderSize = 0;
            button.Click += (_, _) => action();
            bar.Controls.Add(button);
            return button;
        }
        void Input(FlowLayoutPanel bar, Control control)
        {
            control.Margin = new Padding(4, 6, 8, 2);
            bar.Controls.Add(control);
        }
        var title = Bar();
        title.Controls.Add(new Label
        {
            Text = "PI-Link   /   Signal scope", Font = new Font(Font.FontFamily, 17, FontStyle.Bold),
            AutoSize = true, Margin = new Padding(0, 0, 32, 8)
        });
        ActionButton(title, "Demo", Demo);
        freeze = ActionButton(title, "Freeze", () =>
        {
            frozen = !frozen;
            freeze!.Text = frozen ? "Resume" : "Freeze";
        });
        zoom = ActionButton(title, "All samples", () =>
        {
            closeUp = !closeUp;
            zoom!.Text = closeUp ? "All samples" : "First 256";
            DrawSignal();
        });
        ActionButton(title, "Stop", () => Stop("Stopped"));
        var radar = Bar();
        ActionButton(radar, "Scan radars", () => Run(Scan));
        Input(radar, devices);
        profile.Items.AddRange(["v3   /   Rate unknown", "v3   /   15,625 Hz", "v3   /   20,000 Hz", "Legacy U16   /   no CRC"]);
        profile.SelectedIndex = 0;
        Input(radar, profile);
        ActionButton(radar, "Connect radar", () =>
        {
            if (devices.SelectedItem is Radar selected)
                Run(ct => ReadRadar(selected, (Profile)profile.SelectedIndex, ct));
            else status.Text = "Scan first and select a radar you own.";
        });
        var api = Bar();
        ActionButton(api, "Scan QR", () => Run(ScanCode));
        Input(api, pairing);
        ActionButton(api, "Read pitches", () =>
        {
            string text = pairing.Text.Trim();
            pairing.Clear();
            Run(ct => Pitches(text, ct));
        });
        ActionButton(api, "Save pitch CSV", Save);
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.Controls.Add(status);
        shell.RowStyles.Add(new(SizeType.Percent, 100));
        shell.Controls.Add(display);
        plots.RowStyles.Add(new(SizeType.Percent, 50));
        plots.RowStyles.Add(new(SizeType.Percent, 50));
        plots.Controls.Add(adc, 0, 0);
        plots.Controls.Add(fft, 0, 1);
        history.Columns.Add("Pitch", 90);
        history.Columns.Add("mph", 100);
        history.Columns.Add("km/h", 100);
        history.Columns.Add("Confirmed (UTC)", 270);
        history.Columns.Add("Estimated peak (UTC)", 270);
        display.Controls.AddRange([plots, history, preview]);
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.Controls.Add(new Label
        {
            Text = "Radar connects directly over BLE. For pitches, pair with PI Speed Live on your private Wi-Fi.",
            AutoSize = true, ForeColor = Theme.Muted, Padding = new(0, 6, 0, 0)
        });
        demo.Tick += (_, _) => Tick();
        FormClosing += (_, _) => { Stop("Stopped"); demo.Dispose(); };
        Demo();
    }

    void ShowOnly(Control view)
    {
        view.BringToFront();
        freeze.Enabled = zoom.Enabled = view == plots;
    }

    void Stop(string message)
    {
        demo.Stop();
        source?.Cancel();
        source?.Dispose();
        source = null;
        status.Text = message;
        preview.Image?.Dispose();
        preview.Image = null;
        freeze.Text = "Freeze";
        frozen = false;
    }

    async void Run(Func<CancellationToken, Task> operation)
    {
        Stop("Connecting…");
        source = new();
        var token = source.Token;
        try { await operation(token); }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (HttpRequestException ex) when (ex.StatusCode != null)
        {
            Stop($"Pitch API returned {(int)ex.StatusCode}. Check sharing and pair again.");
        }
        catch (TimeoutException) { Stop("No valid data. Check the selected profile and connection."); }
        catch (Exception)
        {
            Stop("Connection stopped. Check device access, Wi-Fi and pairing. Use pairing text if the camera is unavailable.");
        }
    }

    void Demo()
    {
        Stop("Demo");
        ShowOnly(plots);
        step = 0;
        Tick();
        demo.Start();
    }

    void Tick()
    {
        if (frozen) return;
        sampleRate = 15625;
        samples = new int[2048];
        double phase = step++ * .12;
        for (int i = 0; i < samples.Length; i++)
        {
            double t = Math.Tau * i / samples.Length;
            samples[i] = (int)Math.Round(960 * Math.Sin(64 * t + phase) + 320 * Math.Cos(240 * t - phase));
        }
        status.Text = "DEMO    /    Synthetic ADC     •     15,625 Hz     •     2,048 samples     •     Hann FFT";
        DrawSignal();
    }

    void DrawSignal()
    {
        if (samples.Length == 0) return;
        int n = closeUp ? 256 : samples.Length;
        string axis = sampleRate is int rate ? $"{(n - 1) * 1000.0 / rate:F2} ms" : $"sample {n - 1}";
        adc.ShowValues(Array.ConvertAll(samples[..n], v => (double)v), $"{n} samples", axis);
        var bins = Spectrum.Compute(samples);
        string Hz(int k) => sampleRate is int fs ? $"{k * (double)fs / samples.Length:F1} Hz" : $"bin {k}";
        double peak = bins.Max();
        int index = Array.IndexOf(bins, peak);
        fft.ShowValues(bins, peak == 0 ? "No peak" : $"Peak   {Hz(index)}     /     {peak:F1} counts", Hz(bins.Length - 1));
    }

    async Task Scan(CancellationToken token)
    {
        devices.Items.Clear();
        var found = new HashSet<ulong>();
        status.Text = "Scanning for radars for 10 seconds…";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await foreach (var radar in RadarBluetooth.ScanRadars(deadline.Token))
            {
                token.ThrowIfCancellationRequested();
                if (found.Add(radar.Address)) devices.Items.Add(radar);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        status.Text = found.Count == 0 ? "No radar found. Disconnect other apps and try again."
            : "Select your radar and firmware profile, then click Connect radar.";
        if (found.Count > 0) devices.DroppedDown = true;
    }

    async Task ReadRadar(Radar radar, Profile wireProfile, CancellationToken token)
    {
        int gaps = 0;
        status.Text = "Waiting for the first valid radar frame…";
        await foreach (var frame in RadarBluetooth.ReadFrames(radar, wireProfile, token))
        {
            token.ThrowIfCancellationRequested();
            if (frame.Discontinuous) gaps++;
            if (frozen) continue;
            ShowOnly(plots);
            samples = frame.Samples;
            sampleRate = frame.SampleRateHz;
            string rate = sampleRate.HasValue ? $"{sampleRate:N0} Hz" : "Rate unknown";
            status.Text = $"LIVE    /    {frame.Encoding}    •    #{frame.Sequence}    •    {rate}    •    {gaps} gaps";
            DrawSignal();
        }
    }

    async Task ScanCode(CancellationToken token)
    {
        ShowOnly(preview);
        status.Text = "Hold the pairing QR in front of the camera. Keep the phone in the foreground.";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        string text = await QrCamera.Scan(preview, timeout.Token);
        token.ThrowIfCancellationRequested();
        preview.Image?.Dispose();
        preview.Image = null;
        await Pitches(text, token);
    }

    async Task Pitches(string text, CancellationToken token)
    {
        using var client = new PitchClient(text);
        int after = 0, retries = 0;
        status.Text = "Reading current session…";
        while (true)
        {
            PitchBatch batch;
            try { batch = await client.ReadPitches(after, cancellationToken: token); }
            catch (HttpRequestException ex) when (ex.StatusCode is null or HttpStatusCode.TooManyRequests &&
                ex.InnerException is not AuthenticationException && retries < 3)
            {
                await Task.Delay(1000 << retries++, token);
                continue;
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested && retries < 3)
            {
                await Task.Delay(1000 << retries++, token);
                continue;
            }
            token.ThrowIfCancellationRequested();
            retries = 0;
            if (after == 0)
            {
                ShowOnly(history);
                rows.Clear();
                history.Items.Clear();
            }
            foreach (var pitch in batch.Pitches)
            {
                string confirmed = pitch.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
                string peak = pitch.EstimatedPeakAt?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") ?? "";
                rows.Add(FormattableString.Invariant($"{batch.SessionId},{pitch.PitchNumber},{pitch.Speed:R},kmh,{confirmed},{peak}"));
                history.Items.Insert(0, new ListViewItem(new[] { pitch.PitchNumber.ToString(),
                    $"{pitch.Mph:F1}", $"{pitch.Speed:F1}", confirmed, peak }));
            }
            after = batch.NextAfter;
            status.Text = $"PITCHES    /    {batch.State.Replace('_', ' ')}     •     {after} confirmed";
            if (batch.State == "full") return;
        }
    }

    void Save()
    {
        if (rows.Count == 0)
        {
            status.Text = "No confirmed pitches received yet.";
            return;
        }
        using var dialog = new SaveFileDialog { FileName = "pitches.csv", Filter = "CSV|*.csv" };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        const string header = "session_id,pitch_number,speed,unit,confirmed_at,estimated_peak_at";
        try { File.WriteAllLines(dialog.FileName, rows.Prepend(header), new UTF8Encoding(false)); }
        catch (Exception) { status.Text = "Unable to save. Choose another location."; }
    }
}
