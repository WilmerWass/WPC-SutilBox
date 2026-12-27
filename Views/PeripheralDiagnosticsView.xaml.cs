using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Wpc_SutilBox.ViewModels;

namespace Wpc_SutilBox.Views
{
    public partial class PeripheralDiagnosticsView : UserControl
    {
        private System.Windows.Point? _lastPointerPoint;
        private PeripheralDiagnosticsViewModel? _viewModel;
        private ScreenColorTestWindow? _screenTestWindow;

        public PeripheralDiagnosticsView()
        {
            InitializeComponent();
        }

        private void PeripheralDiagnosticsView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_viewModel != null)
                _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            if (_screenTestWindow is { IsVisible: true } oldWindow)
                oldWindow.Close();
            _screenTestWindow = null;

            _viewModel = e.NewValue as PeripheralDiagnosticsViewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += ViewModel_PropertyChanged;
                if (_viewModel.IsTestingScreen)
                    ShowScreenTestWindow();
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(PeripheralDiagnosticsViewModel.IsTestingScreen))
                return;

            if (_viewModel?.IsTestingScreen == true)
                ShowScreenTestWindow();
            else if (_screenTestWindow is { IsVisible: true } window)
                window.Close();
        }

        private void ShowScreenTestWindow()
        {
            if (_screenTestWindow != null || _viewModel == null)
                return;

            var window = new ScreenColorTestWindow(passed =>
            {
                if (_viewModel == null)
                    return;

                if (passed)
                    _viewModel.MarkTestPassedCommand.Execute(null);
                else
                    _viewModel.MarkTestFailedCommand.Execute(null);
            });
            _screenTestWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_screenTestWindow, window))
                    _screenTestWindow = null;
            };
            var owner = Window.GetWindow(this);
            if (owner != null)
                window.Owner = owner;
            window.Show();
        }

        private void KeyboardCaptureTarget_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is IInputElement target)
                Keyboard.Focus(target);
        }

        private void KeyboardCaptureTarget_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is PeripheralDiagnosticsViewModel viewModel)
                viewModel.RecordKey(e.Key == Key.System ? e.SystemKey.ToString() : e.Key.ToString());
            e.Handled = true;
        }

        private void MouseCaptureTarget_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is not PeripheralDiagnosticsViewModel viewModel)
                return;

            string button = e.ChangedButton switch
            {
                MouseButton.Left => "Izquierdo",
                MouseButton.Right => "Derecho",
                MouseButton.Middle => "Central",
                MouseButton.XButton1 or MouseButton.XButton2 => "Adicional",
                _ => string.Empty
            };
            viewModel.RecordMouseButton(button);
            e.Handled = true;
        }

        private void MouseCaptureTarget_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is not PeripheralDiagnosticsViewModel viewModel)
                return;

            string button = e.ChangedButton switch
            {
                MouseButton.Left => "Izquierdo",
                MouseButton.Right => "Derecho",
                MouseButton.Middle => "Central",
                _ => string.Empty
            };
            viewModel.ReleaseMouseButton(button);
            e.Handled = true;
        }

        private void MouseCaptureTarget_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (DataContext is not PeripheralDiagnosticsViewModel viewModel || sender is not IInputElement target)
                return;

            System.Windows.Point current = e.GetPosition(target);
            if (_lastPointerPoint is null || Math.Abs(current.X - _lastPointerPoint.Value.X) >= 8
                || Math.Abs(current.Y - _lastPointerPoint.Value.Y) >= 8)
            {
                viewModel.RecordPointerMove();
                _lastPointerPoint = current;
            }
        }

        private void MouseCaptureTarget_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (DataContext is PeripheralDiagnosticsViewModel viewModel)
                viewModel.RecordMouseWheel();
            e.Handled = true;
        }

        private sealed class ScreenColorTestWindow : Window
        {
            private static readonly (string Name, System.Windows.Media.Brush Background, System.Windows.Media.Brush Foreground)[] Patterns =
            [
                ("BLANCO", System.Windows.Media.Brushes.White, System.Windows.Media.Brushes.Black),
                ("NEGRO", System.Windows.Media.Brushes.Black, System.Windows.Media.Brushes.White),
                ("ROJO", System.Windows.Media.Brushes.Red, System.Windows.Media.Brushes.White),
                ("VERDE", System.Windows.Media.Brushes.Green, System.Windows.Media.Brushes.White),
                ("AZUL", System.Windows.Media.Brushes.Blue, System.Windows.Media.Brushes.White)
            ];

            private readonly Action<bool> _complete;
            private readonly DispatcherTimer _timer;
            private readonly Grid _layout;
            private readonly TextBlock _colorName;
            private readonly TextBlock _progress;
            private int _patternIndex;
            private bool _completed;

            public ScreenColorTestWindow(Action<bool> complete)
            {
                _complete = complete;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Topmost = true;
                Background = Patterns[0].Background;

                _colorName = new TextBlock
                {
                    FontSize = 78,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                };
                _progress = new TextBlock
                {
                    FontSize = 19,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 42)
                };
                _layout = new Grid();
                _layout.Children.Add(_colorName);
                _layout.Children.Add(_progress);
                Content = _layout;
                PreviewKeyDown += (_, args) =>
                {
                    if (args.Key == Key.Escape)
                    {
                        args.Handled = true;
                        Finish(false);
                    }
                };

                _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _timer.Tick += (_, _) => Advance();
                ShowPattern();
            }

            protected override void OnClosed(EventArgs e)
            {
                _timer.Stop();
                if (!_completed)
                {
                    _completed = true;
                    _complete(false);
                }
                base.OnClosed(e);
            }

            private void Advance()
            {
                _patternIndex++;
                if (_patternIndex == Patterns.Length)
                {
                    _timer.Stop();
                    ShowConfirmation();
                    return;
                }

                ShowPattern();
            }

            private void ShowPattern()
            {
                var pattern = Patterns[_patternIndex];
                Background = pattern.Background;
                _colorName.Text = pattern.Name;
                _colorName.Foreground = pattern.Foreground;
                _progress.Text = $"Color {_patternIndex + 1} de {Patterns.Length} · cambia cada 3 segundos · Esc para marcar fallo";
                _progress.Foreground = pattern.Foreground;
                if (!_timer.IsEnabled)
                    _timer.Start();
            }

            private void ShowConfirmation()
            {
                Background = System.Windows.Media.Brushes.Black;
                _layout.Children.Clear();
                var content = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 920
                };
                content.Children.Add(new TextBlock
                {
                    Text = "¿Pudiste ver todos los colores correctamente?",
                    FontSize = 38,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.White,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(20)
                });
                content.Children.Add(new TextBlock
                {
                    Text = "En orden: blanco, negro, rojo, verde y azul",
                    FontSize = 24,
                    Foreground = System.Windows.Media.Brushes.White,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(20, 0, 20, 28)
                });

                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var passed = new System.Windows.Controls.Button
                {
                    Content = "Correcto",
                    MinWidth = 180,
                    Padding = new Thickness(20, 14, 20, 14),
                    Margin = new Thickness(8),
                    FontSize = 21,
                    IsDefault = true
                };
                passed.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
                passed.Click += (_, _) => Finish(true);
                var failed = new System.Windows.Controls.Button
                {
                    Content = "Falló",
                    MinWidth = 180,
                    Padding = new Thickness(20, 14, 20, 14),
                    Margin = new Thickness(8),
                    FontSize = 21,
                    IsCancel = true
                };
                failed.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
                failed.Click += (_, _) => Finish(false);
                buttons.Children.Add(passed);
                buttons.Children.Add(failed);
                content.Children.Add(buttons);
                _layout.Children.Add(content);
            }

            private void Finish(bool passed)
            {
                if (_completed)
                    return;

                _completed = true;
                _timer.Stop();
                Close();
                _complete(passed);
            }
        }
    }
}
