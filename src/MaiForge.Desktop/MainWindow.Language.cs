// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Action? _refreshLanguage;
    private bool _changingLanguage;
    private sealed record ProjectInputs(TextBox[] Fields, ComboBox Count, ComboBox Unit);
    private ProjectInputs? _projectInputs;

    private static string SkinLabel(string path) => path == LocalMedia.Installed("默认") ? Tr("默认") :
        path == LocalMedia.ClassicSkin() ? Tr("经典") : Path.GetFileName(path);

    private void ChangeLanguage(string code)
    {
        InterfaceLanguage.Apply(code);
        _changingLanguage = true;
        try
        {
            RefreshCommandLabels();
            RefreshComponentStatus();
            _refreshLanguage?.Invoke();
            SetGridMeter(_meter, refreshLabels: true);
            RefreshDifficulties();
            if (_draftAnalysis != null && !_pendingText && Drafts.TryGetValue(_id, out var draft))
            {
                int index = _issueIndex;
                _draftFailure = Tr("请检查谱面正文。");
                AnalyzeDraft(draft, true);
                _issueIndex = Math.Min(index, _draftAnalysis!.Errors.Count - 1);
                ShowError();
            }
            RefreshHeader();
            if (TempoPopup.IsVisible) RefreshTempoTitle();
            RefreshInspectorLanguage();
            _warningWindow?.InvalidateLabels();
            RefreshWarnings();
            UpdateCursor(false);
        }
        finally { _changingLanguage = false; }
    }

    private void RefreshInspectorLanguage()
    {
        // Rebuild labels without reloading the chart or committing outstanding project edits.
        var pending = _projectInputs;
        var offset = InspectorScroll.Offset;
        if (_chain is { } chain)
        {
            chain.Length = new TextBox { Text = chain.Length.Text };
            chain.Wait = new TextBox { Text = chain.Wait.Text };
            chain.Preview = Label("", 13, Palette.Aqua);
        }
        RefreshInspector(_tab == 1);
        if (pending != null && _projectInputs is { } current)
        {
            for (int i = 0; i < pending.Fields.Length; i++)
                current.Fields[i].Text = pending.Fields[i].Text;
            current.Count.SelectedIndex = pending.Count.SelectedIndex;
            current.Unit.SelectedIndex = pending.Unit.SelectedIndex;
        }
        InspectorScroll.Offset = offset;
    }
}
