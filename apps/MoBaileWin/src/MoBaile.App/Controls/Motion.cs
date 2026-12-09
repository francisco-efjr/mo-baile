using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace MoBaile.App.Controls;

/// <summary>
/// Movimento que explica mudança, e só quando o Windows deixa
/// (Configurações → Acessibilidade → Efeitos visuais → Efeitos de animação).
/// </summary>
internal static class Motion
{
    private static readonly Windows.UI.ViewManagement.UISettings Settings = new();

    /// <summary>Ajustes › Reduzir animações: corta o movimento mesmo com o Windows permitindo.</summary>
    public static bool ForceReduced { get; set; }

    public static bool Enabled
    {
        get
        {
            if (ForceReduced)
            {
                return false;
            }

            try
            {
                return Settings.AnimationsEnabled;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return true;
            }
        }
    }

    public static EasingFunctionBase EaseOut => new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };

    public static EasingFunctionBase EaseInOut => new CubicEase { EasingMode = EasingMode.EaseInOut };

    public static DoubleAnimation To(DependencyObject target, string property, double to, int ms, EasingFunctionBase? ease = null, double? from = null)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(ms),
            EasingFunction = ease ?? EaseOut,
            EnableDependentAnimation = false,
        };
        if (from is { } f)
        {
            animation.From = f;
        }

        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    /// <summary>
    /// Mostra ou esconde com desvanecer e um leve deslize (o painel "sai" quando o
    /// iPhone conecta). Sem animação: troca na hora.
    /// </summary>
    public static void Reveal(UIElement element, bool show, double offsetY = 16)
    {
        var target = show ? Visibility.Visible : Visibility.Collapsed;
        if (!Enabled)
        {
            element.Opacity = 1;
            element.Visibility = target;
            return;
        }

        if (show && element.Visibility == Visibility.Visible && element.Opacity >= 1)
        {
            return;
        }

        if (!show && element.Visibility == Visibility.Collapsed)
        {
            return;
        }

        if (element.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            element.RenderTransform = translate;
        }

        var story = new Storyboard();
        if (show)
        {
            element.Visibility = Visibility.Visible;
            story.Children.Add(To(element, "Opacity", 1, 260, from: 0));
            story.Children.Add(To(translate, "Y", 0, 320, from: offsetY));
        }
        else
        {
            story.Children.Add(To(element, "Opacity", 0, 180, new CubicEase { EasingMode = EasingMode.EaseIn }));
            story.Children.Add(To(translate, "Y", -offsetY, 180, new CubicEase { EasingMode = EasingMode.EaseIn }));
            story.Completed += (_, _) =>
            {
                element.Visibility = Visibility.Collapsed;
                element.Opacity = 1;
                translate.Y = 0;
            };
        }

        story.Begin();
    }
}
