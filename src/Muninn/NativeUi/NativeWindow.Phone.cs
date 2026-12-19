using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using Muninn.Media;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private async Task SendToPhoneAsync(string[] ids, LanShareSession.Selection[]? images=null,
        SharingProfile? profile=null, EditSelection? selection=null)
    {
        if (closed || (transition && selection == null) || modalDepth > 0 || ids.Length+(images?.Length??0) is < 1 or > 32 ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
            NativePreviewGate.Protected || Application.Current is not App { NativeProduction: true }) return;
        var editor = profile == null ? session.Editor : MediaEditor;
        profile ??= new SharingProfile(Guid.NewGuid(), "Phone", 4000, ShareDestination.Phone);
        int generation=queryGeneration;
        IReadOnlyList<LanShareSession.Adapter> adapters;
        try{adapters=await Task.Run(LanShareSession.Adapters,lifetime.Token);}
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){return;}
        catch(Exception){if(!closed)Notify("Network interfaces could not be checked.");return;}
        if(closed||closingPending||generation!=queryGeneration||modalDepth>0)return;
        if (adapters.Count == 0) { Notify("No available private IPv4 network. Connect to your trusted LAN."); return; }
        LanShareSession? sessionTransfer = null;
        var submitted = new List<Guid>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Task? preparing = null;
        var attempt = new PhonePreparationState(cancel.Token);
        try
        {
            await ShowInWindowOverlayAsync("Send to phone", 520, overlay =>
            {
                var body = new StackPanel();
                overlay.FixedHeader = T("Send to phone", 18, "Fg1", true);
                var intro = T($"{ids.Length} {(selection == null ? "saved clip(s)" : "edited clip")}, {images?.Length??0} screenshot(s) · up to {profile.LimitMB:0.##} MB per video. Muninn prepares phone-compatible MP4 copies without changing the originals. Choose a network interface.", 13, "Fg2");
                intro.TextWrapping = TextWrapping.Wrap;
                intro.Margin = new Thickness(0, 12, 0, 12); body.Children.Add(intro);
                var network = new ComboBox { ItemsSource = adapters.Select(a => $"{a.Name} · {a.Address}").ToArray(), MinHeight = 32 };
                Auto(network, "PhoneNetwork", "Private network interface"); body.Children.Add(network);
                var consent = new CheckBox { Content = "I trust this local network. HTTP is not encrypted.", Margin = new Thickness(0, 12, 0, 8) };
                Auto(consent, "PhoneConsent", "Confirm trusted network and unencrypted HTTP"); body.Children.Add(consent);
                var warning = T("Anyone on this network who obtains the QR link can access these selected files until expiry or close. No cloud upload or firewall changes. If Windows blocks the connection, use another transfer method.", 12, "Fg2");
                warning.TextWrapping = TextWrapping.Wrap; body.Children.Add(warning);
                var status = T("", 12, "Fg2"); status.TextWrapping = TextWrapping.Wrap; status.Margin = new Thickness(0, 12, 0, 8); body.Children.Add(status);
                var qr = new Image { Width = 230, Height = 230, Stretch = System.Windows.Media.Stretch.Uniform, Visibility = Visibility.Collapsed };
                Auto(qr, "PhoneQr", "Scan the temporary local transfer QR code"); body.Children.Add(qr);
                var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
                var close = Btn("Close / revoke", () =>
                {
                    cancel.Cancel();
                    if (!overlay.Busy) overlay.RequestDismiss(false);
                }, null, "StandardButton", 32, "PhoneRevoke");
                actions.Children.Add(close);
                Button? start = null;
                void SyncPreparationControls()
                {
                    overlay.Busy = attempt.Preparing;
                    network.IsEnabled = consent.IsEnabled = attempt.CanConfigure;
                    start!.IsEnabled = attempt.CanStart(network.SelectedIndex >= 0, consent.IsChecked == true);
                }
                async Task PrepareAsync(LanShareSession.Adapter adapter)
                {
                    bool admitted = false;
                    try
                    {
                        await LanShareSession.PrepareAndAdmitAsync(ids.Length, images ?? [], async i =>
                        {
                            status.Text = $"Preparing clip {i + 1} of {ids.Length}…";
                            // The ordinary verified saved-share job also flattens shared replay manifests.
                            if (selection != null)
                            {
                                var edited=await Task.Run(()=>editor.SubmitAsync(ids[i],selection,cancel.Token,share:true,shareProfile:profile),cancel.Token);
                                Guid id = Guid.ParseExact(edited.Id, "N");
                                submitted.Add(id);
                                var done = MediaJobs.Current.CompletionFor(id) ?? throw new ExportException("Phone share job unavailable.");
                                return await done.WaitAsync(cancel.Token);
                            }
                            var job=await Task.Run(()=>editor.QueueSavedShareAsync(ids[i],profile,cancel.Token,phoneCompatible:true),cancel.Token);
                            submitted.Add(job.Id);
                            return await job.Completion.WaitAsync(cancel.Token);
                        }, selected => sessionTransfer = LanShareSession.Start(adapter, selected, true), cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        // QR content is confined to this overlay; never emit it in a log, toast or job.
                        var address=sessionTransfer!.Address.AbsoluteUri;
                        var picture=await Task.Run(()=>
                        {
                            using var generator=new QRCodeGenerator();
                            using var data=generator.CreateQrCode(address,QRCodeGenerator.ECCLevel.M);
                            using var renderer=new PngByteQRCode(data);
                            using var bytes=new MemoryStream(renderer.GetGraphic(6));
                            var bitmap=new BitmapImage();
                            bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=bytes;bitmap.EndInit();bitmap.Freeze();
                            return bitmap;
                        },cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        qr.Source=picture;qr.Visibility=Visibility.Visible;
                        timer.Tick += (_, _) =>
                        {
                            if (sessionTransfer?.Active != true)
                            {
                                timer.Stop(); qr.Source = null; qr.Visibility = Visibility.Collapsed;
                                status.Text = "Session expired. Close and start a new one to share again.";
                            }
                            else status.Text = $"Scan with your phone on the same network. Expires in {Math.Max(0, (int)Math.Ceiling((sessionTransfer.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds / 60))} min.";
                        };
                        status.Text = "Scan with your phone on the same network. Session expires in 10 min.";
                        timer.Start();
                        admitted = true;
                    }
                    catch (OperationCanceledException) { status.Text = "Transfer cancelled."; }
                    catch (Exception)
                    {
                        // Exception strings from networking are intentionally not logged.
                        status.Text = "Could not prepare the selected media or open a local transfer. No external upload occurred.";
                    }
                    finally
                    {
                        try
                        {
                            if (!admitted)
                            {
                                timer.Stop(); qr.Source = null; qr.Visibility = Visibility.Collapsed;
                            }
                            if (!admitted && sessionTransfer != null)
                            {
                                var abandoned = sessionTransfer;
                                sessionTransfer = null;
                                await abandoned.DisposeAsync();
                            }
                        }
                        finally
                        {
                            attempt.Finish(admitted);
                            SyncPreparationControls();
                            if (cancel.IsCancellationRequested) overlay.RequestDismiss(false);
                        }
                    }
                }
                start = Btn("Prepare and start", () =>
                {
                    int index = network.SelectedIndex;
                    if (!attempt.TryStart(index >= 0, consent.IsChecked == true)) return;
                    SyncPreparationControls();
                    preparing = PrepareAsync(adapters[index]);
                }, null, "PrimaryButton", 32, "PhoneStart");
                SyncPreparationControls();
                network.SelectionChanged += (_, _) => SyncPreparationControls();
                consent.Checked += (_, _) => SyncPreparationControls();
                consent.Unchecked += (_, _) => SyncPreparationControls();
                start.Margin = new Thickness(8, 0, 0, 0); actions.Children.Add(start);
                overlay.FixedActions = actions; overlay.InitialFocus = network;
                overlay.AllowOutsideDismiss = () => false;
                return body;
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            cancel.Cancel(); timer.Stop();
            foreach (var job in submitted) MediaJobs.Current.Cancel(job);
            if (preparing != null) await preparing;
            if (sessionTransfer != null) await sessionTransfer.DisposeAsync();
        }
    }
}
