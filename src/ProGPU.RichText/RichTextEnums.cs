namespace ProGPU.RichText;

// Values match the WinUI text object model enumerations, so that layer converts with a cast.

public enum RichTextAlignment { Undefined = 0, Left = 1, Center = 2, Right = 3, Justify = 4 }

public enum RichTextToggle { Off = 0, On = 1, Toggle = 2, Undefined = 3 }

public enum RichTextDirection { LeftToRight = 0, RightToLeft = 1 }

public enum RichTextLineSpacing
{
    Undefined = 0, Single = 1, OneAndHalf = 2, Double = 3, AtLeast = 4, Exactly = 5, Multiple = 6, Percent = 7
}

public enum RichTextMarker
{
    Undefined = 0, None, Bullet, Arabic, LowercaseEnglishLetter, UppercaseEnglishLetter,
    LowercaseRoman, UppercaseRoman, UnicodeSequence, CircledNumber, BlackCircleWingding,
    WhiteCircleWingding, ArabicWide, SimplifiedChinese, TraditionalChinese,
    JapanSimplifiedChinese, JapanKorea, ArabicDictionary, ArabicAbjad, Hebrew,
    ThaiAlphabetic, ThaiNumeric, DevanagariVowel, DevanagariConsonant, DevanagariNumeric
}

public enum RichTextTabAlignment { Left = 0, Center = 1, Right = 2, Decimal = 3, Bar = 4 }

public enum RichTextTabLeader { Spaces = 0, Dots = 1, Dashes = 2, Lines = 3, ThickLines = 4, Equals = 5 }

public enum RichTextUnderline
{
    Undefined = 0, None = 1, Single = 2, Words = 3, Double = 4, Dotted = 5,
    Dash = 6, DashDot = 7, DashDotDot = 8, Wave = 9, Thick = 10, Thin = 11,
    DoubleWave = 12, HeavyWave = 13, LongDash = 14, ThickDash = 15,
    ThickDashDot = 16, ThickDashDotDot = 17, ThickDotted = 18, ThickLongDash = 19
}
