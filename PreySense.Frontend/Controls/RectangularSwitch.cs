using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PreySense.Frontend.Controls
{
    public class RectangularSwitch : ToggleButton
    {
        static RectangularSwitch()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(RectangularSwitch),
                new FrameworkPropertyMetadata(typeof(RectangularSwitch)));
        }

        public static readonly DependencyProperty OnTextProperty =
            DependencyProperty.Register(
                nameof(OnText),
                typeof(string),
                typeof(RectangularSwitch),
                new PropertyMetadata("│"));

        public string OnText
        {
            get => (string)GetValue(OnTextProperty);
            set => SetValue(OnTextProperty, value);
        }

        public static readonly DependencyProperty OffTextProperty =
            DependencyProperty.Register(
                nameof(OffText),
                typeof(string),
                typeof(RectangularSwitch),
                new PropertyMetadata("○"));

        public string OffText
        {
            get => (string)GetValue(OffTextProperty);
            set => SetValue(OffTextProperty, value);
        }

        private bool _togglingFromPointer;

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            _togglingFromPointer = true;
            try { base.OnMouseLeftButtonUp(e); }
            finally { _togglingFromPointer = false; }
        }

        protected override void OnToggle()
        {
            if (!IsEnabled) return;

            // Only use pointer X-coordinate when toggled by an actual mouse click;
            // keyboard (Space/Enter) must always toggle cleanly regardless of cursor position.
            if (_togglingFromPointer)
            {
                var pos = Mouse.GetPosition(this);
                if (ActualWidth > 0 && pos.X >= 0 && pos.X <= ActualWidth && pos.Y >= 0 && pos.Y <= ActualHeight)
                {
                    bool targetState = pos.X > (ActualWidth / 2.0);
                    IsChecked = (IsChecked == targetState) ? !targetState : targetState;
                    return;
                }
            }

            IsChecked = !IsChecked;
        }
    }
}
