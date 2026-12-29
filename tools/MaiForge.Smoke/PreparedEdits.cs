// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia.Controls;
using AvaloniaEdit;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static async Task CheckPreparedEdits(MainWindow w)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w,args);
        Task Wait() => (Task)Call("AwaitEdits")!;
        var code = w.FindControl<TextEditor>("Code")!;
        var data = Directory.CreateTempSubdirectory("MaiForge-Edits-");
        try
        {
            string path = Path.Combine(data.FullName, "maidata.txt");
            const string body = "(120){4}1,2,E\n";
            await File.WriteAllTextAsync(path,"&inote_5=" + body + "&inote_6=(150){4}3,E\n||" + new string('x',81000));
            var session = await MaiForgeProjectSession.OpenAsync(data.FullName);
            var editor = session.Editor;
            Call("ResetSong",editor,session,"Test",null,null);
            SimaiDifficulty Chart() => editor.Document.Difficulties.First(d => d.Id == "5");
            void Add(int beat, string token) =>
                Call("Change", Array.Empty<SimaiNote>(),new[]{new Placement(new Beat(beat,1),token)},"Add");
            Add(2,"3");
            Add(3,"4");
            if (!await (Task<bool>)Call("SaveProject",false)! ||
                await File.ReadAllTextAsync(path) != editor.Document.Text || Chart().Notes.Count != 4)
                throw new Exception("Immediate save lost a pending placement");
            w.FindControl<Control>("Layout")!.IsEnabled = true; // Run restores this after a manual save.
            Call("History",false);
            await Wait();
            if (Chart().Notes.Count != 3) throw new Exception("Undo should only remove the last placement");
            Call("History",true);
            await Wait();
            if (Chart().Notes.Count != 4) throw new Exception("Redo lost pending edit");
            code.Text = "(120){4}5h[,E\n";
            Call("BeginTextEdit");
            code.Text = "(120){4}6,7,E\n";
            await Wait();
            if (Chart().Notes[0].Token != "6" || editor.TextDrafts.Count != 0) throw new Exception("Stale text parse won");
            code.Text = "(120){4}5h[,E\n";
            await Wait();
            if (editor.TextDrafts["5"] != code.Text || Chart().Notes[0].Token != "6")
                throw new Exception("Invalid draft replaced committed text");
            code.Text = body;
            Call("BeginTextEdit");
            Call("SelectDifficulty","6");
            await Wait();
            if (editor.ActiveDifficulty != "6" || editor.TextDrafts.Count != 0 || Chart().Notes[0].Token != "1")
                throw new Exception("Difficulty switch lost text or draft");
            Call("SelectDifficulty","5");
            Call("SelectNotes",new[]{Chart().Notes[0]},true);
            Call("Copy",false);
            Call("Seek",2.0,false);
            Call("Paste");
            Call("Paste");
            await Wait();
            if (Chart().Notes.Count != 4 || Chart().Notes[2].TimeSeconds >= Chart().Notes[3].TimeSeconds)
                throw new Exception("Consecutive pastes lost the updated selection");
            Console.WriteLine("Prepared edits, immediate save, undo/redo, text supersession, switch and paste OK");

            var presenter = (SimaiPresenter)typeof(MainWindow).GetField("_presenter",flags)!.GetValue(w)!;
            int CommentCount()
            {
                w.UpdateLayout();
                code.TextArea.TextView.EnsureVisualLines();
                return ((System.Collections.ICollection)typeof(SimaiPresenter).GetField("_multiline",flags)!
                    .GetValue(presenter)!).Count;
            }
            string original = code.Text;
            code.Document.Insert(0, "|x*\r\n1,2,\n*|");
            if (CommentCount() != 0) throw new Exception("Unexpected block comment");
            code.Document.Remove(1, 1);
            if (CommentCount() != 1) throw new Exception("Missed a comment opener formed by deletion");
            code.Document.Insert(1, "x");
            if (CommentCount() != 0) throw new Exception("Stale comment after insertion");
            code.Text = original;
            await Wait();
            Console.WriteLine("Incremental comment boundaries OK");
        }
        finally { data.Delete(true); }
    }
}
