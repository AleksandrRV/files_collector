using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FilesCollector.App;

/// <summary>Attached behaviours for input fields.</summary>
public static class InputBehaviors
{
    /// <summary>
    /// A text box bound with <c>UpdateSourceTrigger=LostFocus</c> also applies its value when
    /// Enter is pressed, and keeps the focus. Used for numeric fields: a value is checked and
    /// applied once it is complete, not after every keystroke.
    /// </summary>
    public static readonly DependencyProperty CommitOnEnterProperty = DependencyProperty.RegisterAttached(
        "CommitOnEnter",
        typeof(bool),
        typeof(InputBehaviors),
        new PropertyMetadata(false, OnCommitOnEnterChanged));

    public static bool GetCommitOnEnter(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(CommitOnEnterProperty);
    }

    public static void SetCommitOnEnter(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(CommitOnEnterProperty, value);
    }

    /// <summary>Applies the text of a text box to its binding source now (Enter, a shortcut, closing the window).</summary>
    public static void CommitText(TextBox textBox)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty)?.UpdateSource();
    }

    private static void OnCommitOnEnterChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox textBox)
        {
            return;
        }

        textBox.KeyDown -= OnKeyDown;
        if (e.NewValue is true)
        {
            textBox.KeyDown += OnKeyDown;
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox textBox)
        {
            CommitText(textBox);
            textBox.SelectAll();
            e.Handled = true;
        }
    }
}
