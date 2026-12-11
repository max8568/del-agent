using System.ComponentModel;

namespace ProxyDelete;

/// Text on a window that screen readers can read (painted text they cannot): a Label that wraps the way the
/// windows measure it, in the window's font at another size, kept in step when that font changes with the
/// display scale.
internal sealed class TextLabel : Label
{
    public const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;

    private readonly float _px;
    private readonly FontStyle _style;
    private Font? _own;

    /// <param name="px">Text size at 100 %; the window's font is 13.</param>
    public TextLabel(float px = 13, FontStyle style = FontStyle.Regular)
    {
        _px = px;
        _style = style;
        AutoSize = false;
        UseMnemonic = false;
        BackColor = Theme.Paper;
    }

    /// Centered on one line, for a short status message.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Centered { get; init; }

    /// How tall the text is at this width.
    public int HeightFor(int width) => TextRenderer.MeasureText(Text, Font, new Size(Math.Max(1, width), int.MaxValue), Wrap).Height;

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        Refont();
    }

    protected override void OnParentFontChanged(EventArgs e)
    {
        base.OnParentFontChanged(e);
        Refont();
    }

    private void Refont()
    {
        if (Parent is null) return;
        var old = _own;
        var font = Parent.Font;
        _own = new Font(font.FontFamily, font.Size * _px / 13f, _style, font.Unit);
        Font = _own;
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var flags = Centered
            ? TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            : Wrap;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, flags);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _own?.Dispose();
    }
}
