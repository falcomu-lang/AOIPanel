using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Acceptance
{
    partial class Program
    {
        static void VisionAutoSdkFullImage()
        {
            StartLargeApplication();
            string sample = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "..", "..", "..", "..", "samples", "單機16384x20000"));
            string original = Path.Combine(sample, "CAM1.tif");
            string master = Path.Combine(sample, "主配方.json");
            string app = Path.Combine(root, "app");
            string referenceHash = LargeHash(original, 1);
            Check(referenceHash == "C8CB1B512D2125860A895B43DD13A688EE3D55B86C200D04C0660929B47EB25B", "單機全尺寸原圖版本");

            // Preset two SDK responses on visible references in the existing sample:
            // the white seam mark near line 500 and the product edge near the final frame.
            var expectedBoxes = new Dictionary<int, Box>
            {
                { 2, new Box { X = 1018, Y = 487, W = 12, H = 32 } },
                { 40, new Box { X = 10000, Y = 19832, W = 48, H = 24 } }
            };
            string stubConfig = Path.Combine(app, "VisionAuto.Sdk.Stub.json");
            Json.Save(stubConfig, new
            {
                DelayMs = 0,
                Results = Enumerable.Range(1, 40).Select(frame =>
                    expectedBoxes.TryGetValue(frame, out var box)
                        ? (object)new { Grade = "NG", Defects = new[]
                        {
                            new { Type = frame == 2 ? "跨接縫校驗" : "末幅座標校驗", box.X,
                                Y = box.Y - SdkFullSendStart(frame), Width = box.W, Height = box.H }
                        }}
                        : new { Grade = "OK" }).ToArray()
            });

            var options = new StationOptions { Parallelism = 1, PerCameraParallelism = 1 };
            string stationData = Fixture("station");
            Json.Save(Path.Combine(stationData, "station.json"), options);
            string history = Fixture("history");
            var watch = Stopwatch.StartNew();
            var detector = IsolatedProductDetector.Probe(Path.Combine(app, "AoiStation.exe"));
            string trayId;
            try
            {
                Check(detector is IFrameDetector && detector.Version.Contains("STUB"), "廠外 STUB 模式未啟用");
                var station = new Station(new Archive(history), detector, options);
                var monitor = new MainWindow(station, stationData);
                monitor.Show();
                try
                {
                    Ui<ComboBox>(monitor, "Mode").SelectedIndex = 1;
                    Page(monitor, 1);
                    monitor.ChooseFiles = (filter, multiple) => new[] { master };
                    Press(monitor, "OpenMasterButton");
                    Page(monitor, 0);
                    monitor.ChooseFiles = (filter, multiple) => new[] { original };
                    Press(monitor, "ImagesButton");
                    Pump(() => Ui<Button>(monitor, "TriggerButton").IsEnabled, "全尺寸原圖與原全幅配方已就緒", LargeTimeout);
                    Ui<TextBox>(monitor, "ExternalId").Text = "WPF-SDK-FULL";
                    watch.Restart();
                    Press(monitor, "TriggerButton");
                    Pump(() => station.View(() => station.Current?.Closed == true), "全尺寸 40 幅取像完成", LargeTimeout);
                    Pump(() => station.Unsaved.Length == 0 || station.HasSaveFailure, "全尺寸 TIFF 完成封存", LargeTimeout);
                    Check(!station.HasSaveFailure, station.LastEvent);
                    var row = station.Store.Search("WPF-SDK-FULL").Single();
                    trayId = row.Id;
                    Console.WriteLine("PASS SDK FULL MONITOR: one trigger, one CAM 1 tray {0}, acquisition and archive {1:F2} s", trayId, watch.Elapsed.TotalSeconds);
                }
                finally { monitor.Close(); }
            }
            finally { (detector as IDisposable)?.Dispose(); }

            var archive = new Archive(history);
            var tray = archive.Read(trayId);
            var camera = tray.Cameras.Single();
            var preset = Json.Load<Layout>(master);
            string recipe = Path.Combine(sample, preset.ActiveCameras().Single().Full);
            Check(tray.Config.MasterName == preset.MasterName && tray.Config.FrameHeight == 500 && tray.Config.Frames == 40 &&
                tray.Config.Overlap == 50 && tray.FrameOnly && !tray.Incomplete && tray.Detector.Contains("STUB") &&
                camera.Id == 1 && camera.CompleteFrames == 40 && camera.Spans.Count == 40 &&
                tray.Slots.Count == 20 && tray.Slots.All(slot => slot.State == "未檢測") &&
                camera.Recipe.Stages.Values.Single().SequenceEqual(File.ReadAllBytes(recipe)), "原主配方、CAM 1 幅數、配方位元組及判定模式");

            var frames = camera.Inspections.OrderBy(frame => frame.Frame).ToArray();
            var schedule = camera.InspectionSchedule.OrderBy(item => item.Frame).ToArray();
            Check(frames.Length == 40 && schedule.Length == 40 && schedule.Select(s => s.InspectorId).Distinct().Count() == 1,
                "40 筆 SDK 呼叫應由同一實例完成");
            var rows = new List<string> { "frame,raw_start,raw_end,send_start,send_end,send_height,overlap,inspector_call,verdict,defect_count,local_x,local_y,tiff_x,tiff_y,width,height" };
            var reader = new MainWindow(new Station(archive), stationData);
            reader.Show();
            try
            {
                Page(reader, 2);
                Ui<TextBox>(reader, "Query").Text = trayId;
                Press(reader, "SearchButton");
                var historyFrames = Ui<ListBox>(reader, "HistoryFrames");
                var viewer = Ui<ImageViewer>(reader, "HistoryImage");
                Pump(() => historyFrames.Items.Count == 40 && Ui<TextBlock>(reader, "HistoryImageStatus").Text.Contains("像素指紋已核對"),
                    "歷史依流水號重開並核對 TIFF", LargeTimeout);
                for (int i = 0; i < frames.Length; i++)
                {
                    int number = i + 1;
                    int rawStart = i * 500;
                    int sendStart = SdkFullSendStart(number);
                    int height = i == 0 ? 500 : 550;
                    var frame = frames[i];
                    var timing = schedule[i];
                    var span = camera.Spans[i];
                    Check(span.Frame == number && span.Start == rawStart && span.Count == 500 && span.Issue == null &&
                        frame.Frame == number && frame.RawStart == rawStart && frame.SendStart == sendStart && frame.Height == height &&
                        timing.Camera == 1 && timing.Frame == number && timing.RawStart == rawStart && timing.RawEnd == rawStart + 500 &&
                        timing.InspectorCall == number && timing.InspectorId != null &&
                        timing.StartedUtc.HasValue && timing.FinishedUtc.HasValue && string.IsNullOrEmpty(timing.Error) &&
                        !string.IsNullOrWhiteSpace(frame.Outcome.AoiResultJson) && string.IsNullOrEmpty(frame.Outcome.Error),
                        "幅 " + number + " 缺少連續行表、SDK 呼叫或回傳");
                    var visible = (FrameInspection)historyFrames.Items[i];
                    Check(visible.Frame == number && visible.SendStart == sendStart && visible.Height == height &&
                        visible.Verdict == frame.Verdict && visible.Outcome.Defects.Count == frame.Outcome.Defects.Count,
                        "重開的歷史缺少幅 " + number);
                    string coordinates = ",,,,,";
                    if (expectedBoxes.TryGetValue(number, out var expected))
                    {
                        var local = frame.Outcome.Defects.Single().Bounds;
                        Check(frame.Verdict == "NG" && local.X == expected.X && local.Y + sendStart == expected.Y &&
                            local.W == expected.W && local.H == expected.H, "幅 " + number + " TIFF 座標");
                        coordinates = string.Join(",", local.X, local.Y, expected.X, expected.Y, expected.W, expected.H);
                    }
                    else Check(frame.Verdict == "OK" && frame.Outcome.Defects.Count == 0, "幅 " + number + " 預期 OK");
                    rows.Add(string.Join(",", number, rawStart, rawStart + 499, sendStart, sendStart + height - 1, height,
                        rawStart - sendStart, timing.InspectorCall, frame.Verdict, frame.Outcome.Defects.Count, coordinates));
                }
                File.WriteAllLines(Path.Combine(root, "frames.csv"), rows);
                historyFrames.ScrollIntoView(historyFrames.Items[39]);
                reader.UpdateLayout();
                Render(reader, "SDK-full-history");
                var list = Ui<ListBox>(reader, "DefectList");
                Check(list.Items.Count == 2, "歷史頁應有兩個逐幅紅框");
                int index = 0;
                foreach (var expected in expectedBoxes.OrderBy(item => item.Key))
                {
                    list.SelectedIndex = index++;
                    viewer.BringIntoView();
                    string caption = "幅 " + expected.Key + " TIFF 紅框";
                    var layer = (Canvas)viewer.FindName("Marks");
                    var surface = (Canvas)viewer.FindName("Surface");
                    Pump(() =>
                    {
                        double zoom = surface.Width / 16384;
                        return zoom >= 1 && layer.Children.OfType<Rectangle>().Any(red => red.Stroke == Brushes.Red &&
                            Math.Abs(Canvas.GetLeft(red) / zoom - expected.Value.X) < .001 &&
                            Math.Abs(Canvas.GetTop(red) / zoom - expected.Value.Y) < .001 &&
                            Math.Abs(red.Width / zoom - expected.Value.W) < .001 &&
                            Math.Abs(red.Height / zoom - expected.Value.H) < .001);
                    }, caption, LargeTimeout);
                    Render(reader, "SDK-full-box-" + expected.Key, 144);
                    Console.WriteLine("PASS SDK FULL BOX frame {0}: WPF red rectangle TIFF ({1},{2},{3},{4})",
                        expected.Key, expected.Value.X, expected.Value.Y, expected.Value.W, expected.Value.H);
                }
            }
            finally { reader.Close(); }

            string savedHash = LargeHash(archive.FileFor(trayId, camera.Image), 1);
            Check(savedHash == referenceHash, "合成 TIFF 像素不得漏行或重複重疊行");
            Console.WriteLine("PASS SDK FULL PIXELS: 16384x20000 Gray8, input and archived SHA-256 {0}", savedHash);
            Console.WriteLine("PASS SDK FULL HISTORY: same original full recipe, 40/40 SDK replies and 40/40 history records, 38 OK, 2 NG; no lost frames");
        }

        static int SdkFullSendStart(int frame) => frame == 1 ? 0 : (frame - 1) * 500 - 50;
    }
}
