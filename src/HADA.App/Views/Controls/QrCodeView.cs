using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using QRCoder;

namespace HADA.App.Views.Controls;

/// <summary>A text as a QR code, black on white in every style, as a phone's camera expects it.</summary>
public sealed class QrCodeView : Control
{
    /// <summary>How many modules of white a code must have around it to be recognized.</summary>
    private const int QuietZone = 4;

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<QrCodeView, string?>(nameof(Text));

    private bool[,]? _modules;

    static QrCodeView() => AffectsRender<QrCodeView>(TextProperty);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The dark modules of the code, without the white around it; <see langword="null"/> for no text.</summary>
    internal static bool[,]? ModulesOf(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);

        // The generator surrounds the code with white of its own; what counts is inside it.
        var size = data.ModuleMatrix.Count - (2 * QuietZone);
        var modules = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                modules[row, column] = data.ModuleMatrix[row + QuietZone][column + QuietZone];
            }
        }

        return modules;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            _modules = ModulesOf(Text);
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_modules is not { } modules)
        {
            return;
        }

        var size = modules.GetLength(0);

        // Whole pixels for each module: an edge between two of them would show as a grey line.
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var module = Math.Floor(Math.Min(Bounds.Width, Bounds.Height) * scale / (size + (2 * QuietZone))) / scale;
        var side = module * (size + (2 * QuietZone));
        context.FillRectangle(Brushes.White, new Rect(0, 0, side, side));
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (modules[row, column])
                {
                    context.FillRectangle(
                        Brushes.Black, new Rect((column + QuietZone) * module, (row + QuietZone) * module, module, module));
                }
            }
        }
    }
}
