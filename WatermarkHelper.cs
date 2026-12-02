using System.Windows;
using System.Windows.Controls;

namespace Nunute;

public static class WatermarkHelper
{
    public static readonly DependencyProperty WatermarkProperty =
        DependencyProperty.RegisterAttached(
            "Watermark",
            typeof(string),
            typeof(WatermarkHelper),
            new PropertyMetadata(string.Empty, OnWatermarkChanged));

    private static readonly DependencyPropertyKey HasWatermarkPropertyKey =
        DependencyProperty.RegisterAttachedReadOnly(
            "HasWatermark",
            typeof(bool),
            typeof(WatermarkHelper),
            new PropertyMetadata(false));

    public static readonly DependencyProperty HasWatermarkProperty =
        HasWatermarkPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasTextPropertyKey =
        DependencyProperty.RegisterAttachedReadOnly(
            "HasText",
            typeof(bool),
            typeof(WatermarkHelper),
            new PropertyMetadata(false));

    public static readonly DependencyProperty HasTextProperty =
        HasTextPropertyKey.DependencyProperty;

    public static string GetWatermark(DependencyObject obj) =>
        (string)obj.GetValue(WatermarkProperty);

    public static void SetWatermark(DependencyObject obj, string value) =>
        obj.SetValue(WatermarkProperty, value);

    public static bool GetHasWatermark(DependencyObject obj) =>
        (bool)obj.GetValue(HasWatermarkProperty);

    public static bool GetHasText(DependencyObject obj) =>
        (bool)obj.GetValue(HasTextProperty);

    private static void OnWatermarkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox textBox)
            return;

        string newWatermark = e.NewValue as string ?? string.Empty;
        textBox.SetValue(HasWatermarkPropertyKey, !string.IsNullOrEmpty(newWatermark));
        textBox.SetValue(HasTextPropertyKey, !string.IsNullOrEmpty(textBox.Text));

        textBox.TextChanged -= OnTextBoxTextChanged;
        if (!string.IsNullOrEmpty(newWatermark))
            textBox.TextChanged += OnTextBoxTextChanged;
    }

    private static void OnTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
            textBox.SetValue(HasTextPropertyKey, !string.IsNullOrEmpty(textBox.Text));
    }
}