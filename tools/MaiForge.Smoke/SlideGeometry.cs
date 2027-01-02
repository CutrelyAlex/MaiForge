// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static void CheckSlideGeometry()
    {
        static void Require(bool ok, string token)
        {
            if (!ok) throw new Exception("Slide geometry: " + token);
        }
        static Scene Parse(string token, bool alpha = false) =>
            new(SimaiDocument.Parse("&inote_5=(150){4}" + token + ",E", majdataAlpha: alpha).Difficulties.Single());

        int cases = 0, arrows = 0;
        foreach (var shape in Notation.Shapes)
        for (int start = 1; start <= 8; start++)
        for (int end = 1; end <= 8; end++)
        foreach (int turn in shape == "V" ? new[] { Notation.Wrap(start - 2), Notation.Wrap(start + 2) } : new[] { 0 })
        {
            string path;
            try { path = Notation.Path(start, shape, end, turn); }
            catch (ArgumentException) { continue; }
            string token = $"{start}{path}[4:1]";
            var routes = Parse(token).Notes.Single().Routes;
            var alpha = Parse(token, true).Notes.Single().Routes;
            cases++;
            if (shape == "w")
            {
                Require(routes.Count == 3 && alpha.Count == 3, token);
                for (int i = 0; i < 3; i++)
                    Require(routes[i].Fan == i - 1 && (routes[i].Points[^1] - FieldGeometry.Key(end + i - 1)).Length < .01, token);
                continue;
            }
            var route = routes.Single();
            var layout = route.Parts.Single().Layout ?? throw new Exception(token);
            Require(alpha.Single().Parts.Single().Layout == layout, token);
            Require(layout.Guide(0).Position == FieldGeometry.Key(start) && layout.Guide(1).Position == FieldGeometry.Key(end), token);
            arrows += layout.Arrows.Length;
            for (int i = 0; i < layout.Arrows.Length; i++)
            {
                var bar = layout.Arrows[i];
                Require((layout.Guide((i + 1d) / (layout.Arrows.Length + 1)).Position - bar.At).Length < .01, token);
                Require(float.IsFinite(bar.Direction), token);
            }
            // Measure the editable centreline against the authored path, independent of rotation.
            float length = 0;
            SKPoint previous = FieldGeometry.Key(start);
            foreach (var bar in layout.Arrows)
            {
                length += (bar.At - previous).Length;
                previous = bar.At;
            }
            length += (FieldGeometry.Key(end) - previous).Length;
            Require(Math.Abs((route.Points.Length - 1) * 5 - length) < 55, token + " turn count");
        }
        Require(cases == 616 && arrows == 18536, "incomplete set of standard slides");
        foreach (string token in new[] { "8xqq6qq4[4:7]", "3qq1qq7[4:7]", "5xpp7pp1[4:7]", "2pp4pp6[2:3]", "8xqq6qq4qq2qq8[4:15]" })
        {
            var route = Parse(token).Notes.Single().Routes.Single();
            int segments = token.Contains("4:15") ? 4 : 2;
            Require(route.Parts.Count == segments && route.Parts.All(p => p.Layout?.Arrows.Length == 22), token);
            Require(route.Points.Length / segments is > 205 and < 220, token + " extra loop");
        }
        Console.WriteLine($"{cases} standard slide variations, Alpha layouts, Wi-Fi and chained pp/qq OK");
    }
}
