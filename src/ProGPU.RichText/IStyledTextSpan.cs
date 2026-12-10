namespace ProGPU.RichText;

/// <summary>Lets <see cref="StyledTextBuffer{TSpan,TStyle}"/> store a framework's own span type.</summary>
public interface IStyledTextSpan<TSelf, TStyle>
    where TSelf : struct, IStyledTextSpan<TSelf, TStyle>
{
    string Text { get; }
    TStyle Style { get; }
    static abstract TSelf Create(string text, TStyle style);
}
