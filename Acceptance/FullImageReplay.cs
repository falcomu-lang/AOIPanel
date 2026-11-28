using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void FullImageReplay(string sampleFolder, int count)
        {
            StartLargeApplication();
            var cameras = Enumerable.Range(1, count).ToArray();
            int columnsPerCamera = count == 1 ? 2 : 3;
            int expectedSlots = count * columnsPerCamera * 10;
            string sample = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "..", "..", "..", "..", "samples", sampleFolder));
            var files = cameras.Select(camera => Path.Combine(sample, "CAM" + camera + ".tif")).ToArray();
            int markerOffset = count == 1 ? 0 : 1;
            var hashes = files.Select((file, index) => LargeHash(file, index + 1, markerOffset)).ToArray();
            Check(hashes.Distinct().Count() == count, "各機輸入應有獨立的像素內容");
            if (count == 1) Check(hashes[0] == "C8CB1B512D2125860A895B43DD13A688EE3D55B86C200D04C0660929B47EB25B", "CAM 1 範例像素版本");
            var clicks = new List<string> { "page,tray,column,row,camera,localColumn,x,y,pixel" };
            string history = Fixture("history");
            var station = new Station(new Archive(history));
            Check(!station.Store.Search("").Any(), "請使用空白驗收目錄");
            var window = new MainWindow(station, Fixture("settings"));
            string id;
            window.Show();
            try
            {
                Page(window, 1);
                window.ChooseFiles = (f, m) => new[] { Path.Combine(sample, "主配方.json") };
                Press(window, "OpenMasterButton");
                Page(window, 0);
                window.ChooseFiles = (f, m) => files.Reverse().ToArray();
                Press(window, "ImagesButton");
                Pump(() => Ui<TextBlock>(window, "SourceStatus").Text.Contains(count + " 支") &&
                    Ui<Button>(window, "TriggerButton").IsEnabled, "下一盤就緒", LargeTimeout);
                Press(window, "TriggerButton");
                Pump(() => station.View(() => station.Current != null && station.Current.Closed), "監控連拍 40 幅", LargeTimeout);
                Pump(() => station.Unsaved.Length == 0 || station.HasSaveFailure, "監控盤寫檔", LargeTimeout);
                Check(!station.HasSaveFailure, station.LastEvent);
                var tray = station.Store.Search("").Single();
                id = tray.Id;
                Check(id == station.Current.Id && tray.CaptureOnly && !tray.Incomplete &&
                    tray.Config.FrameHeight == 500 && tray.Config.Frames == 40 && tray.Config.Overlap == 50 &&
                    tray.Config.Rows == 10 && tray.Config.Columns == count * columnsPerCamera &&
                    tray.Config.ActiveCameras().All(p => p.Rows == 10 && p.Columns == columnsPerCamera &&
                        p.ExpectedProducts == columnsPerCamera * 10 && p.Mode == "全幅") &&
                    tray.Slots.Count == expectedSlots && tray.Slots.All(s => s.State == "未檢測") &&
                    tray.Cameras.Select(c => c.Id).SequenceEqual(cameras), "原盤設定及片位");
                foreach (var cam in tray.Cameras)
                {
                    Check(cam.CompleteFrames == 40 && cam.Spans.Count == 40, "CAM " + cam.Id + " 封存幅數");
                    for (int i = 0; i < 40; i++)
                    {
                        var span = cam.Spans[i];
                        Check(span.Frame == i + 1 && span.Start == i * 500 && span.Count == 500 && span.Issue == null, "原盤行表第 " + (i + 1) + " 幅");
                    }
                    string savedHash = LargeHash(station.Store.FileFor(id, cam.Image), cam.Id, markerOffset);
                    Check(hashes[cam.Id - 1] == savedHash, "CAM " + cam.Id + " 原圖與封存 TIFF 像素不同");
                    Console.WriteLine("PASS PIXELS CAM{0} 16384x20000 Gray8: input={1} archived={2}", cam.Id, hashes[cam.Id - 1], savedHash);
                }
                Console.WriteLine("PASS MONITOR {0}: one trigger, one {1}x10 tray, {2} camera(s) each 40/40 x 500 rows, {3} uninspected slots",
                    id, tray.Config.Columns, count, tray.Slots.Count);
                if (count > 1) VerifyButtons(window, tray, false, clicks, cameras);
                Render(window, "monitor");
            }
            finally { window.Close(); }

            var reopened = new Station(new Archive(history));
            var reader = new MainWindow(reopened, Fixture("settings"));
            reader.Show();
            try
            {
                Page(reader, 2);
                Ui<TextBox>(reader, "Query").Text = id;
                Press(reader, "SearchButton");
                var list = Ui<ComboBox>(reader, "HistoryList");
                Pump(() => list.Items.Count == 1 && ((string)list.SelectedItem)?.StartsWith(id) == true &&
                    Ui<Button>(reader, "ReplayHistoryButton").IsEnabled, "歷史依流水號查詢", LargeTimeout);
                var viewer = Ui<ImageViewer>(reader, "HistoryImage");
                Pump(() => ((TextBlock)viewer.FindName("ScaleLabel")).Text.Contains("16384 × 20000"), "歷史原圖顯示", LargeTimeout);
                if (count > 1)
                {
                    VerifyButtons(reader, reopened.Store.Read(id), true, clicks, cameras);
                    Check(clicks.Count == 1 + 2 * expectedSlots, "監控與歷史的逐格點選筆數");
                    File.WriteAllLines(Path.Combine(root, "slots.csv"), clicks);
                    Console.WriteLine("PASS SLOTS {0} monitor + {0} history clicks: tray, camera, local coordinates and pixel marker matched", expectedSlots);
                }
                Render(reader, "history");
                Press(reader, "ReplayHistoryButton");
                Pump(() => Ui<ScrollViewer>(reader, "ReplayPage").IsVisible && Ui<Button>(reader, "ReplayTrigger").IsEnabled,
                    "以原設定回放", LargeTimeout);
                Press(reader, "ReplayTrigger");
                Pump(() => Ui<Button>(reader, "StepButton").IsEnabled, "回放就緒", LargeTimeout);
                Press(reader, "PauseButton");
                for (int i = 0; i < 40; i++)
                {
                    Press(reader, "StepButton");
                    string raw = string.Format("原幅 {0}　原圖行 {1}–{2}　共 500 行", i + 1, i * 500, (i + 1) * 500 - 1);
                    Pump(() => Ui<TextBlock>(reader, "RawLabel").Text == raw &&
                        (i == 39 || Ui<Button>(reader, "StepButton").IsEnabled), raw, LargeTimeout);
                    int overlap = i == 0 ? 0 : 50;
                    string send = string.Format("送檢行 {0}–{1}　共 {2} 行　重疊 {3} 行",
                        i * 500 - overlap, (i + 1) * 500 - 1, 500 + overlap, overlap);
                    var selector = Ui<ComboBox>(reader, "PreviewCamera");
                    Check(selector.Items.Count == count, "逐機回放選單");
                    for (int cam = 1; cam <= count; cam++)
                    {
                        selector.SelectedIndex = cam - 1;
                        Check((string)selector.SelectedItem == "CAM " + cam &&
                            Ui<TextBlock>(reader, "RawLabel").Text == raw &&
                            Ui<TextBlock>(reader, "SendLabel").Text.StartsWith(send), "CAM " + cam + " " + send);
                        var preview = reopened.CameraPreviews[cam];
                        int firstRow = preview.Raw.Bytes[markerOffset] | (preview.Raw.Bytes[markerOffset + 1] << 8);
                        Check(preview.Job.Camera == cam && preview.Job.Frame == i + 1 && firstRow == i * 500 &&
                            preview.Raw.Bytes[markerOffset + 2] == cam, "回放單步幅序或像素相機不符");
                    }
                    if (i == 1) Render(reader, "replay-step-2");
                }
                Pump(() => reopened.Unsaved.Length == 0 || reopened.HasSaveFailure, "回放盤寫檔", LargeTimeout);
                Check(!reopened.HasSaveFailure, reopened.LastEvent);
                var replay = reopened.Store.Read(reopened.Current.Id);
                Check(replay.Parent == id && replay.Id != id && replay.Cameras.Count == count && replay.Cameras.All(c => c.CompleteFrames == 40) &&
                    reopened.Store.Search("").Count() == 2, "回放盤來源及幅數");
                foreach (var cam in replay.Cameras)
                    Check(LargeHash(reopened.Store.FileFor(replay.Id, cam.Image), cam.Id, markerOffset) == hashes[cam.Id - 1], "CAM " + cam.Id + " 回放盤 TIFF 像素");
                Console.WriteLine("PASS HISTORY source={0} replay={1}: reopened by ID, 40 manual steps, all raw and overlap ranges matched", id, replay.Id);
            }
            finally { reader.Close(); }
        }
    }
}
