// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Automation;
using Avalonia.Controls;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class LibraryPage
    {
        private Guid? _mediaId;
        private ReferenceMedia _mediaSelection;
        private ReferenceAssets? _mediaInfo;
        private CancellationTokenSource? _inspection, _download;
        internal bool Downloading => _download != null;
        private string _transferStatus = "";
        private TextBlock? _transferLabel;

        private void SelectMedia(Guid? id)
        {
            if (_mediaId == id) return;
            _inspection?.Cancel();
            _inspection = null;
            _mediaId = id;
            _mediaSelection = ReferenceMedia.None;
            _mediaInfo = null;
            if (Online && id.HasValue && _session != null) InspectMedia(id.Value, _session.Token);
        }

        private async void InspectMedia(Guid id, CancellationToken session)
        {
            using var inspection = _inspection = CancellationTokenSource.CreateLinkedTokenSource(session);
            try
            {
                // Only query the selected online version, after keyboard navigation has settled.
                await Task.Delay(180, inspection.Token);
                var info = await _owner.ReferenceLibrary.MediaInfo(id, inspection.Token);
                if (_inspection != inspection || inspection.IsCancellationRequested || info == null) return;
                _mediaInfo = info;
                Details();
            }
            catch (OperationCanceledException) when (inspection.IsCancellationRequested) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally { if (_inspection == inspection) _inspection = null; }
        }

        private Control MediaOptions(LibraryEntry item, LibraryEntry? local)
        {
            var available = local?.Media ?? ReferenceMedia.None;
            var possible = ReferenceMedia.Audio | ReferenceMedia.Video;
            if (_mediaInfo is { Track: null }) possible &= ~ReferenceMedia.Audio;
            if (_mediaInfo is { Video: null }) possible &= ~ReferenceMedia.Video;
            _mediaSelection &= possible & ~available;
            var add = Icon(DownloadIcon, Tr("补齐所选媒体"), () =>
            {
                if (local != null && _mediaSelection != ReferenceMedia.None)
                    StartDownload(item, _mediaSelection, Path.GetDirectoryName(local.File)!, local);
            }, caption: true);
            add.IsVisible = local != null && (possible & ~available) != 0;
            add.IsEnabled = _download == null && _mediaSelection != ReferenceMedia.None;
            Control Option(ReferenceMedia kind, string label)
            {
                bool present = (available & kind) != 0;
                bool absent = !present && (possible & kind) == 0;
                var size = _mediaInfo?.For(kind)?.Length;
                string status = present ? Tr("已下载") : absent ? Tr("未提供") :
                    size is > 0 ? $"{size.Value / 1048576d:0.#} MiB" : "";
                var check = new CheckBox
                {
                    Content = label, IsChecked = present || (_mediaSelection & kind) != 0,
                    IsEnabled = !present && !absent && _download == null, FontSize = 13, MinHeight = 28
                };
                AutomationProperties.SetName(check, label);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (present || absent || _mediaId != item.Source) return;
                    if (check.IsChecked == true) _mediaSelection |= kind;
                    else _mediaSelection &= ~kind;
                    add.IsEnabled = _download == null && _mediaSelection != ReferenceMedia.None;
                };
                var option = Rows("Auto,Auto", check, Text(status, 11, Palette.Muted));
                ToolTip.SetTip(option, present ? Tr("本地已有该文件") : absent ?
                    kind == ReferenceMedia.Audio ? Tr("该谱面未提供音频") : Tr("该谱面未提供视频") :
                    Tr("仅下载你拥有或获准使用的媒体。"));
                return option;
            }
            var audio = Option(ReferenceMedia.Audio, Tr("音频"));
            var video = Option(ReferenceMedia.Video, Tr("视频"));
            return Rows("Auto,Auto", Pair(audio, video), add);
        }

        internal void CancelDownload() => _download?.Cancel();

        private async void StartDownload(LibraryEntry item, ReferenceMedia media, string directory, LibraryEntry? existing)
        {
            if (_download != null || item.Source is not Guid id) return;
            using var source = _download = new CancellationTokenSource();
            var token = source.Token;
            var info = _mediaId == id ? _mediaInfo : null;
            _transferStatus = (existing == null ? Tr("正在下载参考谱面…") : Tr("正在下载媒体…")) + "  " + item.Title;
            var progress = new Progress<ReferenceProgress>(update =>
            {
                if (_download != source || token.IsCancellationRequested) return;
                string kind = update.Kind == ReferenceMedia.Audio ? Tr("音频") : Tr("视频");
                string size = update.Total is > 0 ? $"{update.Received / 1048576d:F1} / {update.Total.Value / 1048576d:F1} MiB"
                    : $"{update.Received / 1048576d:F1} MiB";
                _transferStatus = $"{kind}  {size}    ·    {item.Title}";
                if (_transferLabel != null) _transferLabel.Text = _transferStatus;
            });
            try
            {
                Footer();
                Details();
                // Media transfers are independent of search and view changes. Only the chosen source is updated.
                var api = _owner.ReferenceLibrary;
                var result = await Task.Run(() => existing == null
                    ? api.Download(id, directory, token, media, progress, info)
                    : api.Supplement(id, existing.File, media, token, progress, info), token);
                if (existing == null) await Catalog.Update(index => index.Add(result.File, source: id));
                if (_mediaId == id)
                {
                    _mediaSelection = ReferenceMedia.None;
                    if (result.Warnings.Length > 0) _mediaInfo = null;
                }
                if (result.Warnings.Length > 0)
                    _owner.Info(item.Title + "  ·  " + string.Join("  ·  ", result.Warnings), true);
                else
                    _owner.Info((existing == null ? Tr("已加入本地曲库") : Tr("媒体下载完成")) + "  ·  " + result.File);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { _owner.Info(Tr("已取消")); }
            catch (Exception ex) { _owner.Error(ex.Message); }
            finally
            {
                // A completed file may remain after cancellation of the next one. Never resurrect a removed path.
                if (existing != null)
                {
                    try
                    {
                        await Catalog.Update(index => index.Find(existing.File)?.Source != id ? index :
                            index.Edit(existing.File, entry => entry with { Media = MajdataLibrary.Available(entry.File) }));
                    }
                    catch (Exception ex) { _owner.Error(ex.Message); }
                }
                _download = null;
                _transferLabel = null;
                if (_session != null)
                {
                    if (Online) { Footer(); Details(); }
                    else Refresh();
                }
            }
        }
    }
}
