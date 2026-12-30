// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Keep the carrier and the borrowed path independent, including their durations.</summary>
public static class CarrierEditing
{
    public static bool IsHold(SimaiNoteKind kind) => kind is SimaiNoteKind.Hold or SimaiNoteKind.TouchHold;
    public static bool IsTouch(SimaiNoteKind kind) => kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold;

    private static string Position(SimaiNoteKind kind, string source)
    {
        if (kind is not (SimaiNoteKind.Tap or SimaiNoteKind.Hold or SimaiNoteKind.Touch or SimaiNoteKind.TouchHold))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (IsTouch(kind) == char.IsAsciiLetter(source[0])) return source;
        if (IsTouch(kind)) return (source.EndsWith('d') ? "D" : "A") + source[0];
        if (source[0] == 'C') return "1";
        return source[1..] + (source[0] is 'D' or 'E' ? "d" : "");
    }

    private static string Validate(string token)
    {
        if (!NoteExpressionParser.TryParse(token, out var result, out var error))
            throw new ArgumentException(error);
        if (result.trajectory == null) throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        return token;
    }

    public static string Create(SimaiNoteKind kind, string path, Beat body, NoteFlags flags)
    {
        if (!SlidePathParser.TryReadPosition(path,0,out _,out _))
            throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        string head = Position(kind,path[..Notation.HeadSize(path)]);
        if (IsHold(kind)) head += "h[" + Notation.Ratio(body) + "]";
        return Validate(Notation.SetFlags(head,flags) + "~[" + path + "]");
    }

    public static string ChangeType(SimaiNote note, SimaiNoteKind kind, Beat body)
    {
        if (!note.Carrier || !NoteExpressionParser.TryParse(note.Token,out var data,out _))
            throw new ArgumentException(Tr("请在 Simai 中编辑。"));
        if (note.Kind == kind) return note.Token;
        var position = Position(kind,Notation.Zone(note));
        var token = note.Token;
        if (data.position.HasCustomRadius && kind != SimaiNoteKind.Touch)
        {
            // A numeric radius is only legal on a single Touch. Never remove a skin or a path.
            int start = Notation.HeadSize(token);
            while (start < token.Length && token.AsSpan(start).StartsWith("~["))
            {
                if (SlidePathParser.TryReadTrajectoryBorrow(token,start,out _,out var after))
                {
                    start = after;
                    continue;
                }
                int end = token.IndexOf(']',start);
                if (!SlidePathParser.LooksLikeSkinPath(token[(start+2)..end]))
                {
                    token = token.Remove(start,end-start+1);
                    break;
                }
                start = end+1;
            }
        }
        return Validate(Notation.PreserveAttachments(token, raw =>
        {
            string tail = raw[Notation.HeadSize(raw)..];
            if (kind != SimaiNoteKind.Tap) tail = tail.Replace("$","");
            if (!IsTouch(kind)) tail = tail.Replace("f","");
            if (data.IsHold && !IsHold(kind))
            {
                tail = tail.Replace("h","");
                if (data.duration.Length > 0) tail = tail.Replace(data.duration,"");
            }
            if (!data.IsHold && IsHold(kind))
            {
                // Head modifiers must precede the duration. Leave trailing skin/path placeholders at the end.
                int afterFlags = tail.TrimEnd('\uE000').Length;
                tail = tail.Insert(afterFlags,"h[" + Notation.Ratio(body) + "]");
            }
            return position + tail;
        }));
    }

    public static string BodyDuration(SimaiNote note, string duration)
    {
        if (!note.Carrier || !IsHold(note.Kind)) throw new ArgumentException(Tr("请检查音符时长。"));
        return Validate(Notation.PreserveAttachments(note.Token, raw =>
        {
            int open = raw.IndexOf('[');
            return open < 0 ? raw.Insert(raw.IndexOf('h')+1,duration)
                : raw[..open] + duration + raw[(raw.IndexOf(']',open)+1)..];
        }));
    }
}
