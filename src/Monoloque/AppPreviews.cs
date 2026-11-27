using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Monoloque.Core;

namespace Monoloque;

internal static class AppPreviews
{
    internal static Dictation[] Examples =>
    [
        new("Die neue Startseite bekommt mehr Platz für die Überschrift. Den Entwurf schicke ich morgen.",
            "", [], [], "", "Whisper / GPU · Qwen / NPU", null),
        new("Setz für Mittwoch einen Termin mit dem Team an und häng die Projektübersicht an.",
            "", [], [], "", "Whisper / GPU", null),
        new("El primer borrador está listo. Revisamos los detalles juntos el jueves.",
            "", [], [], "", "Whisper / GPU · Qwen / NPU", null)
    ];

    internal static int Export(string output)
    {
        Directory.CreateDirectory(output);
        var temporary = Directory.CreateTempSubdirectory("Monoloque-previews-");
        try
        {
            var panel = new Panel(temporary.FullName, forTests: true);
            foreach (var state in new[] { "aufnahme", "verarbeitung", "diktat" })
            {
                panel.ShowPreview(state);
                Render(panel, panel.Width, double.PositiveInfinity, Path.Combine(output, state + ".png"));
            }

            var history = new HistoryWindow(Examples, _ => Task.FromResult(false), () => { });
            Render(history, 520, 445, Path.Combine(output, "verlauf.png"));
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "preview-error.txt"), error.ToString());
            return 1;
        }
        finally { temporary.Delete(recursive: true); }
    }

    private static void Render(Window window, double width, double maxHeight, string path)
    {
        if (!window.IsVisible)
            window.Show();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, maxHeight));
        var height = double.IsPositiveInfinity(maxHeight) ? Math.Ceiling(content.DesiredSize.Height) : maxHeight;
        if (height < 60)
            throw new InvalidOperationException("Preview window did not render.");
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();

        var drawing = new DrawingVisual();
        using (var canvas = drawing.RenderOpen())
        {
            var rect = new Rect(0, 0, width, height);
            canvas.DrawRectangle((Brush)Application.Current.Resources["Panel"], null, rect);
            canvas.DrawRectangle(new VisualBrush(content), null, rect);
        }

        const double scale = 2;
        var image = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
