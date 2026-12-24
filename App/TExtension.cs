using System.Windows.Markup;

namespace PackSwitch;

/// <summary>Translated text inside XAML: {l:T 'English text'}.</summary>
public sealed class TExtension(string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => T(english);
}
