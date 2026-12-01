namespace Msync.Runtime;

internal readonly ref struct NativePathView
{
    private readonly ReadOnlySpan<char> source;
    private readonly bool windows;
    private readonly int rootLength;

    internal NativePathView(ReadOnlySpan<char> source, bool windows, int rootLength)
    {
        this.source = source;
        this.windows = windows;
        this.rootLength = rootLength;
    }

    internal NativePathView(ReadOnlySpan<char> source, bool windows)
        : this(source, windows, RootEnd(source, windows)) { }

    private ReadOnlySpan<char> Separators => windows ? "/\\" : "/";
    internal ReadOnlySpan<char> RootName => source[..rootLength];
    internal bool RootDirectory => source.Length > rootLength && IsSeparator(source[rootLength]);
    internal ReadOnlySpan<char> Relative => source[rootLength..].TrimStart(Separators);
    internal bool IsAbsolute => RootDirectory && (!windows || rootLength > 0);
    internal bool HasParent => FilenameStart != 0;
    internal int FilenameStart
    {
        get
        {
            ReadOnlySpan<char> rest = source[rootLength..];
            int separator = windows ? rest.LastIndexOfAny('/', '\\') : rest.LastIndexOf('/');
            return rootLength + separator + 1;
        }
    }

    internal ReadOnlySpan<char> Filename => source[FilenameStart..];
    internal ReadOnlySpan<char> Stem
    {
        get { ReadOnlySpan<char> filename = Filename; return filename[..ExtensionStart(filename)]; }
    }
    internal ReadOnlySpan<char> Extension
    {
        get { ReadOnlySpan<char> filename = Filename; return filename[ExtensionStart(filename)..]; }
    }

    internal ReadOnlySpan<char> Component(NativePathComponent component) => component switch
    {
        NativePathComponent.Filename => Filename,
        NativePathComponent.Stem => Stem,
        _ => Extension
    };

    private bool IsSeparator(char character) => character == '/' || windows && character == '\\';

    internal static int ExtensionStart(ReadOnlySpan<char> filename)
    {
        int dot = filename.LastIndexOf('.');
        return dot > 0 && !filename.SequenceEqual("..") ? dot : filename.Length;
    }

    internal static int RootEnd(ReadOnlySpan<char> text, bool windows)
    {
        if (!windows) return 0;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':') return 2;
        if (text.Length < 3 || !WindowsSeparator(text[0]) || !WindowsSeparator(text[1]) || WindowsSeparator(text[2])) return 0;
        int index = 2;
        while (index < text.Length && !WindowsSeparator(text[index])) ++index;
        return index;
    }

    private static bool WindowsSeparator(char character) => character is '/' or '\\';
}
