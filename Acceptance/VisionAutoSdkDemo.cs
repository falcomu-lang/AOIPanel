using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void VisionAutoSdkDemo(bool windows)
        {
            string appDir = Path.Combine(root, "app");
            string exe = Path.Combine(appDir, "AoiStation.exe");
            string history = Fixture("history");
            string stationData = Fixture("station");
            var oneWorker = new StationOptions { Parallelism = 1, PerCameraParallelism = 1 };
            Json.Save(Path.Combine(stationData, "station.json"), oneWorker);
            Json.Save(Path.Combine(appDir, "VisionAuto.Sdk.Stub.json"), new
            {
                DelayMs = 20,
                Results = new object[]
                {
                    new { Grade = "OK" },
                    new { Grade = "NG", ObjectCount = 2, Defects = new[]
                    {
                        new { Type = "暗點", ObjectIndex = 1, X = 32, Y = 55, Width = 24, Height = 30 },
                        new { Type = "刮傷", ObjectIndex = 2, X = 174, Y = 140, Width = 18, Height = 80 }
                    }},
                    new { ErrorCode = "LocateFailed", Error = "模擬定位失敗" },
                    new { Grade = "OK" }
                }
            });

            var plan = Plan(1, "全幅", root);
            plan.Full = Path.Combine(root, "recipe", "stub_recipe.json");
            var layout = new Layout { Frames = 4, FrameHeight = 500, Overlap = 50, Cameras = new[] { plan } };
            var image = new Raster(256, 2000, PixelFormats.Gray8);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    image.Bytes[y * image.Stride + x] = (byte)(105 + (x / 4 + y / 30) % 100);
            // Paint visible reference marks to confirm the displayed TIFF position of the two configured boxes.
            for (int y = 505; y < 535; y++)
                for (int x = 32; x < 56; x++)
                    image.Bytes[y * image.Stride + x] = 35;
            for (int y = 590; y < 670; y++)
                for (int x = 174; x < 192; x++)
                    image.Bytes[y * image.Stride + x] = 230;
            string inputFile = Path.Combine(root, "CAM1.tif");
            image.Save(inputFile);
            var input = new[] { ReplayInput.From(image, null) };
            var archive = new Archive(history);
            var captureOnly = new Station(archive, null, oneWorker);
            var seed = new ReplaySource(captureOnly, layout, input, true, "SDK-INPUT");
            while (!seed.Done) seed.Step();
            Saved(captureOnly);

            var adapter = IsolatedProductDetector.Probe(exe);
            try
            {
                Check(adapter is IFrameDetector && adapter.Version.Contains("模擬模式") && adapter.Version.Contains("STUB"), "SDK 版本或隔離介面");
                var station = new Station(archive, adapter, oneWorker);
                var invalidPlan = Json.Copy(plan);
                invalidPlan.Full = Path.Combine(Fixture("故障配方"), "stub_recipe.json");
                File.WriteAllText(invalidPlan.Full, "{ bad json");
                var invalidLayout = Json.Copy(layout);
                invalidLayout.Cameras = new[] { invalidPlan };
                try
                {
                    new ReplaySource(station, invalidLayout, input, false, "BAD-SDK-RECIPE");
                    throw new Exception("破損 JSON 仍開盤");
                }
                catch (InvalidDataException ex)
                {
                    Check(ex.Message.Contains("CAM 1") && station.Current == null, "配方預檢未擋住開盤：" + ex.Message);
                }
                var source = new ReplaySource(station, layout, input, false, "SDK-CHECK");
                while (!source.Done) source.Step();
                Saved(station);
                CheckSdkTray(new Archive(history).Read(source.Id), image);
                var color = new Raster(257, 500, PixelFormats.Bgr24);
                var colorLayout = Json.Copy(layout);
                colorLayout.Frames = 1;
                var colorRun = new ReplaySource(station, colorLayout, new[] { ReplayInput.From(color, null) }, false, "SDK-BGR");
                colorRun.Step();
                Saved(station);
                var colorFrame = new Archive(history).Read(colorRun.Id).Cameras.Single().Inspections.Single();
                Check(colorFrame.Verdict == "OK" && colorFrame.Outcome.AoiResultJson != null, "BGR24 SDK 送檢");
                Console.WriteLine("PASS SDK 0.8.19.0: supplied STUB DLL, isolated Gray8/BGR24 calls, broken JSON rejected; four frames OK/NG/NG/OK; TIFF boxes at Y=505/590; LocateFailed preserved; all grayscale TIFF pixels match. " + source.Id);
            }
            finally { (adapter as IDisposable)?.Dispose(); }

            if (!windows) return;
            using (var app = StartSdkWindow(exe, stationData, history))
            {
                try
                {
                    var ui = new StationControls(app);
                    ui.Until(() => ui.Id("DllStatus")?.Current.Name.Contains("模擬模式") == true, "主視窗顯示 STUB 模擬模式");
                    ui.Select("歷史查閱");
                    ui.Set("Query", seed.Id);
                    ui.Click("SearchButton");
                    ui.Until(() => ui.Id("ReplayHistoryButton")?.Current.IsEnabled == true, "查回練習盤");
                    ui.Click("ReplayHistoryButton");
                    ui.Until(() => ui.Id("ReplayTrigger")?.Current.IsEnabled == true, "載入原盤設定");
                    ui.Select("現場監控");
                    ui.SelectMode();
                    ui.Set("ExternalId", "WPF-SDK");
                    ui.Click("TriggerButton");
                    ui.Until(() => new Archive(history).Search("WPF-SDK").Count() == 1, "WPF 觸發和封存");
                    Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode == 0, "關閉模擬版主視窗");
                }
                finally { if (!app.HasExited) { app.Kill(); app.WaitForExit(); } }
            }

            var record = new Archive(history).Search("WPF-SDK").Single();
            Check(record.Parent == seed.Id, "WPF 回放未保留原盤來源");
            CheckSdkTray(record, image);
            using (var app = StartSdkWindow(exe, stationData, history))
            {
                try
                {
                    var ui = new StationControls(app);
                    ui.Select("歷史查閱");
                    ui.Set("Query", record.Id);
                    ui.Click("SearchButton");
                    ui.Until(() => ui.Id("HistoryFrames")?.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Count == 4, "重開後查四筆逐幅結果");
                    Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode == 0, "關閉歷史查閱");
                }
                finally { if (!app.HasExited) { app.Kill(); app.WaitForExit(); } }
            }
            CaptureSdkHistory(exe, history, record.Id);
            VisionAutoEquipmentModes(exe, layout);
            Console.WriteLine("PASS SDK WPF: no password requested; monitor triggered " + record.Id +
                "; reopened EXE and queried all four frames, version and both red TIFF boxes.");
        }

        static void VisionAutoEquipmentModes(string exe, Layout layout)
        {
            var cfg = Json.Copy(layout);
            cfg.Frames = 1;
            string settings = Fixture("equipment-stub");
            string master = Path.Combine(settings, "master.json");
            Json.Save(master, cfg);
            var profile = new DeviceProfile();
            var camera = profile.Cameras[0];
            camera.Server = "fixture";
            camera.Ccf = Path.Combine(settings, "fixture.ccf");
            File.WriteAllText(camera.Ccf, "test only");
            profile.Save(Path.Combine(settings, "devices.json"));

            var adapter = IsolatedProductDetector.Probe(exe);
            try
            {
                var station = new Station(new Archive(Path.Combine(settings, "history")), adapter);
                Check(station.DetectorSimulationOnly, "隔離工作程序未傳回模擬限制");
                const string blocked = "模擬檢測 DLL 只可離線使用，實機請選僅取像";
                var input = new InputCamera { CameraId = 1, Width = 120, Format = PixelFormats.Gray8 };
                var rig = new FixtureRig();
                using (var session = new SaperaSession(station, new DeviceTransport(rig, profile), 1,
                    () => new TriggerSettings { Layout = cfg, Cameras = new[] { input } }))
                {
                    RejectStubEquipment(() => session.Start(), blocked);
                    Check(rig.WheelOpens == 0 && station.Current == null, "備機層擋住前已啟動設備或開盤");
                }
                var source = new SaperaSource(station, 1);
                RejectStubEquipment(() => source.Trigger(cfg, new[] { input }, new[] { new TriggerBoundary { NewOrigin = 0 } },
                    false, "SDK-DIRECT-REJECTED"), blocked);
                Check(File.ReadLines(Path.Combine(station.Store.Root, "events.jsonl"))
                    .Any(line => line.Contains("SDK-DIRECT-REJECTED") && line.Contains(blocked)),
                    "取像入口拒收原因應可依盤號查詢");

                rig = new FixtureRig();
                int connections = 0;
                var window = new MainWindow(station, settings) { ShowActivated = false, ShowInTaskbar = false,
                    Width = 1300, Height = 900, CreateRig = () => { connections++; return rig; } };
                window.Show();
                try
                {
                    Page(window, 1);
                    window.ChooseFiles = (filter, multiple) => new[] { master };
                    Press(window, "OpenMasterButton");
                    Page(window, 0);
                    var captureSource = Ui<ComboBox>(window, "CaptureSource");
                    var mode = Ui<ComboBox>(window, "Mode");
                    var external = Ui<TextBox>(window, "ExternalId");
                    captureSource.SelectedIndex = 1;
                    Check(!mode.IsEnabled && mode.SelectedIndex == 0 && Ui<TextBlock>(window, "Notice").Text == blocked &&
                        Ui<TextBlock>(window, "SourceStatus").Text.Contains("模擬 DLL · 僅取像"), "實機來源應顯示僅取像");
                    Render(window, "SDK-equipment-lock");

                    mode.SelectedIndex = 1; // Exercise the command guard even if a caller bypasses the disabled selector.
                    Press(window, "StartDevice");
                    Check(connections == 0 && rig.Connected.Count == 0 && rig.WheelOpens == 0 && station.Current == null &&
                        Ui<TextBlock>(window, "NextReady").Text.Contains(blocked), "實機生產在連接設備前應被拒絕");
                    Console.WriteLine("PASS SDK EQUIPMENT GUARD: physical production rejected before rig creation, connect, wheel open or tray; WPF, session and direct source checked.");

                    mode.SelectedIndex = 0;
                    external.Text = "SDK-EQUIPMENT-CAPTURE";
                    Press(window, "StartDevice");
                    Pump(() => Ui<TextBlock>(window, "NextReady").Text.Contains("下一盤已就緒"), "實機僅取像仍可啟動");
                    rig.Edge(1);
                    var pixels = new Raster(120, 500, PixelFormats.Gray8);
                    rig.Pixels(1, 0, pixels);
                    Pump(() => station.Store.Search("SDK-EQUIPMENT-CAPTURE").Any(), "僅取像盤封存");
                    var tray = station.Store.Search("SDK-EQUIPMENT-CAPTURE").Single();
                    Check(connections == 1 && tray.CaptureOnly && tray.Slots.All(s => s.State == "未檢測") &&
                        tray.Cameras.Single().Inspections.Count == 0 &&
                        station.Store.Original(tray, tray.Cameras.Single()).Bytes.SequenceEqual(pixels.Bytes),
                        "實機僅取像應封存像素並保留未檢測");
                    StopDeviceAndWait(window);

                    captureSource.SelectedIndex = 2;
                    Check(mode.IsEnabled, "Compare 模擬可選檢測");
                    mode.SelectedIndex = 1;
                    external.Text = "SDK-COMPARE";
                    Press(window, "StartDevice");
                    Pump(() => Ui<Button>(window, "ManualTrayButton").IsEnabled, "Compare 模擬就緒");
                    Press(window, "ManualTrayButton");
                    Pump(() => station.Store.Search("SDK-COMPARE").Any(), "Compare 模擬檢測封存");
                    var simulated = station.Store.Search("SDK-COMPARE").Single();
                    Check(connections == 1 && simulated.FrameOnly && simulated.Detector.Contains("STUB") &&
                        simulated.Cameras.Single().Inspections.Single().Verdict == "OK" &&
                        simulated.Slots.All(s => s.State == "未檢測"), "Compare 模擬需保留逐幅結果");
                    Render(window, "SDK-compare-allowed");
                    StopDeviceAndWait(window);
                    Console.WriteLine("PASS SDK EQUIPMENT ALLOWED: physical capture-only fixture archived exact pixels; Compare simulation archived STUB frame OK, products uninspected.");
                }
                finally { window.Close(); }
            }
            finally { (adapter as IDisposable)?.Dispose(); }
        }

        static void RejectStubEquipment(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException e) when (e.Message == reason) { return; }
            throw new InvalidOperationException("模擬介接器未被實機路徑攔下");
        }

        static Process StartSdkWindow(string exe, string stationData, string history)
        {
            var start = new ProcessStartInfo(exe, "--station-data \"" + stationData + "\" --history \"" + history + "\"")
            { UseShellExecute = false };
            start.EnvironmentVariables.Remove("VISIONAUTO_PASSWORD");
            return Process.Start(start);
        }

        static void CheckSdkTray(Tray tray, Raster original)
        {
            var camera = tray.Cameras.Single();
            var frames = camera.Inspections.OrderBy(f => f.Frame).ToArray();
            Check(tray.FrameOnly && tray.Detector.Contains("STUB") && tray.Slots.Count == 30 && tray.Slots.All(s => s.State == "未檢測"),
                "模擬結果不得流入逐枚放行");
            Check(frames.Select(f => f.Verdict).SequenceEqual(new[] { "OK", "NG", "NG", "OK" }), "SDK 回傳序列");
            Check(frames[1].SendStart == 450 && frames[1].Height == 550 &&
                frames[1].Outcome.Defects.Select(d => d.Bounds.Y + frames[1].SendStart).SequenceEqual(new[] { 505, 590 }) &&
                frames[1].Outcome.AoiResultJson.Contains("ObjectIndex"), "缺陷框位置與原始 SDK 回傳");
            Check(frames[2].Outcome.Error.Contains("LocateFailed") && frames[2].Outcome.Error.Contains("模擬定位失敗"),
                "缺少錯誤碼或說明");
            var archive = new Archive(Path.Combine(root, "history"));
            Check(Raster.Load(archive.FileFor(tray.Id, camera.Image)).Bytes.SequenceEqual(original.Bytes), "封存 TIFF 像素");
        }

        static void CaptureSdkHistory(string exe, string history, string trayId)
        {
            StartLargeApplication();
            var detector = IsolatedProductDetector.Probe(exe);
            var window = new MainWindow(new Station(new Archive(history), detector), root)
            { Width = 1450, Height = 960, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            try
            {
                Page(window, 2);
                Ui<TextBox>(window, "Query").Text = trayId;
                Press(window, "SearchButton");
                var frames = Ui<ListBox>(window, "HistoryFrames");
                var viewer = Ui<ImageViewer>(window, "HistoryImage");
                var marks = (Canvas)viewer.FindName("Marks");
                Pump(() => frames.Items.Count == 4 && marks.Children.OfType<Rectangle>().Count(r => r.Stroke == Brushes.Red) == 2,
                    "實際歷史畫面有兩個紅框");
                frames.BringIntoView();
                window.UpdateLayout();
                Render(window, "SDK-history", 144);
                viewer.BringIntoView();
                window.UpdateLayout();
                Render(window, "SDK-TIFF", 144);
                CheckSdkExistingMaster(window);
            }
            finally { window.Close(); (detector as IDisposable)?.Dispose(); }
        }

        static void CheckSdkExistingMaster(MainWindow window)
        {
            string sample = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "..", "..", "..", "..", "samples", "雙機16384x20000"));
            string master = Path.Combine(sample, "主配方.json");
            string imageDirectory = Fixture("master-replay-images");
            var paths = new string[2];
            for (int camera = 1; camera <= paths.Length; camera++)
            {
                paths[camera - 1] = Path.Combine(imageDirectory, "CAM" + camera + ".tif");
                new Raster(256, 20000, PixelFormats.Gray8).Save(paths[camera - 1]);
            }

            Ui<ComboBox>(window, "Mode").SelectedIndex = 1;
            Page(window, 1);
            window.ChooseFiles = (filter, multiple) => new[] { master };
            Press(window, "OpenMasterButton");
            Page(window, 0);
            window.ChooseFiles = (filter, multiple) => paths;
            Press(window, "ImagesButton");
            Pump(() => Ui<Button>(window, "TriggerButton").IsEnabled, "既有主配方與兩機原圖就緒");
            Ui<TextBox>(window, "ExternalId").Text = "WPF-SDK-MASTER";
            Press(window, "TriggerButton");
            var archive = window.Runtime.Store;
            Pump(() => archive.Search("WPF-SDK-MASTER").Any(), "供應方 SDK 執行原主配方", 45000);
            var saved = archive.Search("WPF-SDK-MASTER").Single();
            var original = Json.Load<Layout>(master);
            Check(saved.FrameOnly && saved.Detector.Contains("STUB") && saved.Config.MasterName == original.MasterName &&
                saved.Slots.Count == 60 && saved.Cameras.Count == 2, "既有雙機主配方的盤面與模式");
            foreach (var camera in saved.Cameras)
            {
                var originalPlan = original.Cameras.Single(item => item.Camera == camera.Id);
                var parameters = File.ReadAllBytes(Path.Combine(sample, originalPlan.Full));
                Check(camera.Recipe.Stages.Values.Single().SequenceEqual(parameters) &&
                    camera.Inspections.Count == 40 && camera.Inspections.All(frame => frame.Outcome.AoiResultJson != null),
                    "CAM " + camera.Id + " 原參數位元組或 SDK 結果遺失");
            }
            Console.WriteLine("PASS SDK MASTER: original dual-camera master and both camera JSON files passed WPF replay; 60 slots, 40 SDK outcomes per camera, original recipe bytes preserved. " + saved.Id);
        }
    }
}
