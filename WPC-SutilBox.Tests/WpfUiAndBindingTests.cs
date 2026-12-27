using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Wpc_SutilBox.Views;
using Xunit;

namespace Wpc_SutilBox.Tests;

public class WpfUiAndBindingTests
{
    [Fact]
    public void Keyboard_MapsSpanishEnyeAndUsesLargerKeys()
    {
        var viewModel = new PeripheralDiagnosticsViewModel(
            new EmptyPeripheralDiagnosticService(),
            new TestLogService());
        viewModel.TestTargets.Add(new PeripheralTestTarget { Category = "Teclado" });
        viewModel.TestCategoryCommand.Execute("Teclado");

        var spanishEnyeKey = System.Windows.Input.KeyInterop.KeyFromVirtualKey(0xC0).ToString();
        Assert.Equal("Oem3", spanishEnyeKey);
        viewModel.RecordKey(spanishEnyeKey);

        var enyeKey = Assert.Single(viewModel.KeyboardRows.SelectMany(row => row), key => key.Key == spanishEnyeKey);
        Assert.Equal("Ñ", enyeKey.Label);
        Assert.True(enyeKey.IsObserved);
        Assert.Equal(48, enyeKey.Width);
    }

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = new();

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message) && !IsIgnored(message))
                Errors.Add(message);
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message) && !IsIgnored(message))
                Errors.Add(message);
        }

        private static bool IsIgnored(string msg)
        {
            // Filter out benign trace messages that are not binding failures
            return msg.Contains("BindingExpression (hash=") && msg.Contains("AttachToContext");
        }
    }

    [Fact]
    public void MainWindow_AllSections_RenderWithoutBindingErrors()
    {
        Exception? threadException = null;
        List<string> bindingErrors = new();
        List<string> renderedSections = new();
        int expectedSectionCount = 0;

        var thread = new Thread(() =>
        {
            var listener = new BindingErrorListener();
            try
            {
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
                PresentationTraceSources.DataBindingSource.Listeners.Add(listener);

                App app;
                if (System.Windows.Application.Current is App existingApp)
                {
                    app = existingApp;
                }
                else
                {
                    app = new App();
                    app.InitializeComponent();
                }
                app.ChangeTheme(true);
                app.ChangeAccentColor("#4F46E5");
                Assert.NotNull(app.TryFindResource("DangerButtonStyle"));
                Assert.NotNull(app.TryFindResource("SurfaceElevatedBrush"));
                Assert.IsType<Grid>(new ProcessManagerView().Content);

                var mouseViewModel = new PeripheralDiagnosticsViewModel(
                    new EmptyPeripheralDiagnosticService(),
                    new TestLogService());
                mouseViewModel.TestTargets.Add(new PeripheralTestTarget { Category = "Mouse" });
                mouseViewModel.TestTargets.Add(new PeripheralTestTarget { Category = "Teclado" });
                mouseViewModel.TestTargets.Add(new PeripheralTestTarget { Category = "Audio" });
                mouseViewModel.TestCategoryCommand.Execute("Mouse");
                var mouseView = new PeripheralDiagnosticsView { DataContext = mouseViewModel };
                var mouseTarget = Assert.IsType<Border>(mouseView.FindName("MouseCaptureTarget"));
                Assert.IsType<Border>(mouseView.FindName("KeyboardCaptureTarget"));
                Assert.IsType<System.Windows.Controls.Button>(mouseView.FindName("SpeakerLeftTestButton"));
                Assert.IsType<System.Windows.Controls.Button>(mouseView.FindName("SpeakerRightTestButton"));
                mouseTarget.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Middle)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent
                });
                Assert.Equal(1, mouseViewModel.MiddleClicks);
                Assert.True(mouseViewModel.IsMiddleMouseButtonPressed);
                mouseTarget.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Middle)
                {
                    RoutedEvent = UIElement.PreviewMouseUpEvent
                });
                Assert.False(mouseViewModel.IsMiddleMouseButtonPressed);
                mouseViewModel.TestCategoryCommand.Execute("Teclado");
                mouseViewModel.RecordKey("A");
                Assert.True(Assert.Single(mouseViewModel.KeyboardRows.SelectMany(row => row), key => key.Key == "A").IsObserved);
                mouseView.Measure(new System.Windows.Size(1000, 650));
                mouseView.Arrange(new Rect(0, 0, 1000, 650));
                mouseView.UpdateLayout();
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(mouseView.FindName("KeyboardCaptureTarget")).Visibility);
                mouseViewModel.TestCategoryCommand.Execute("Audio");
                mouseView.UpdateLayout();
                Assert.True(mouseViewModel.IsTestingAudio);

                var services = new ServiceCollection();
                app.ConfigureServices(services);
                using var provider = services.BuildServiceProvider();

                var mainWindow = provider.GetRequiredService<MainWindow>();
                var mainVm = provider.GetRequiredService<MainViewModel>();
                mainVm.GamesViewModel = provider.GetRequiredService<GamesViewModel>();
                mainWindow.DataContext = mainVm;

                mainWindow.Width = 1180;
                mainWindow.Height = 700;
                var content = (FrameworkElement)mainWindow.Content;
                content.Measure(new System.Windows.Size(1180, 700));
                content.Arrange(new Rect(0, 0, 1180, 700));
                content.UpdateLayout();
                PumpDispatcher();

                var screenshotDir = Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..", "test_screenshots", "ui_render"));
                Directory.CreateDirectory(screenshotDir);

                var sectionsToTest = new[]
                {
                    AppSection.Dashboard,
                    AppSection.RevisarPC,
                    AppSection.Desinstalador,
                    AppSection.Rendimiento,
                    AppSection.Privacidad,
                    AppSection.ZonaGamer,
                    AppSection.Herramientas,
                    AppSection.CentralDeshacer,
                    AppSection.Configuracion,
                    AppSection.Escaneo,
                    AppSection.TestRed,
                    AppSection.ProgramasActualizar,
                    AppSection.InicioWindows,
                    AppSection.Optimizaciones,
                    AppSection.PuntosRestauracion,
                    AppSection.BackupFormatear,
                    AppSection.PostFormateo,
                    AppSection.Historial,
                    AppSection.Drivers,
                    AppSection.Batería,
                    AppSection.Benchmark,
                    AppSection.SaludDiscos,
                    AppSection.Periféricos,
                    AppSection.RepararWindows,
                    AppSection.CompatibilidadWin11,
                    AppSection.EditorPerfiles,
                    AppSection.AcercaDe
                };
                expectedSectionCount = sectionsToTest.Length;

                foreach (var section in sectionsToTest)
                {
                    Trace.WriteLine($"[TEST-RENDER] Testing section: {section}");
                    mainVm.CurrentSection = section;
                    content.UpdateLayout();
                    PumpDispatcher(30);

                    content.Measure(new System.Windows.Size(1180, 700));
                    content.Arrange(new Rect(0, 0, 1180, 700));
                    content.UpdateLayout();
                    PumpDispatcher(20);

                    Assert.Equal(section, mainVm.CurrentSection);

                    var rtb = new RenderTargetBitmap(1180, 700, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(content);

                    var pngPath = Path.Combine(screenshotDir, $"ui_{section}.png");
                    using (var fs = File.Create(pngPath))
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(rtb));
                        encoder.Save(fs);
                    }
                    renderedSections.Add(section.ToString());
                }

                AssertTabHeaders<PcCenterView>(content, mainVm, AppSection.RevisarPC,
                    "Resumen", "CPU", "RAM", "Tarjeta gráfica", "Pantalla", "Placa y BIOS", "Batería");
                AssertTabHeaders<GamesView>(content, mainVm, AppSection.ZonaGamer,
                    "Compatibilidad", "Biblioteca", "Rendimiento", "Optimización", "Recomendaciones");
                var gamesView = FindVisualChild<GamesView>(content);
                Assert.NotNull(gamesView);
                var gamerLabels = FindVisualChildren<TextBlock>(gamesView!)
                    .Select(textBlock => textBlock.Text)
                    .ToArray();
                Assert.Contains("Juegos populares · Sin evaluación disponible", gamerLabels);
                Assert.Contains("Valorant", gamerLabels);
                Assert.Contains("Sin evaluar", gamerLabels);

                mainVm.CurrentSection = AppSection.Configuracion;
                content.UpdateLayout();
                PumpDispatcher();
                var settingsView = FindVisualChild<SettingsView>(content);
                Assert.NotNull(settingsView);
                var settingsLabels = FindVisualChildren<TextBlock>(settingsView!)
                    .Select(textBlock => textBlock.Text)
                    .ToArray();
                Assert.Contains("Interfaz y experiencia", settingsLabels);
                Assert.Contains("Módulos y barra lateral", settingsLabels);
                AssertTabHeaders<DiskHealthView>(content, mainVm, AppSection.SaludDiscos,
                    "Mapa del disco", "Limpieza");
                var diskHealthView = FindVisualChild<DiskHealthView>(content);
                Assert.NotNull(diskHealthView);
                var diskTabs = diskHealthView!.FindName("ModuleTabs") as System.Windows.Controls.TabControl;
                Assert.NotNull(diskTabs);
                diskTabs!.SelectedIndex = 1;
                content.UpdateLayout();
                PumpDispatcher();
                var cleanupView = FindVisualChild<CleanupView>(content);
                Assert.NotNull(cleanupView);
                app.ChangeTheme(false);
                content.UpdateLayout();
                PumpDispatcher();
                app.ChangeTheme(true);
                content.UpdateLayout();
                PumpDispatcher();
                AssertTabHeaders<ConnectionsCenterView>(content, mainVm, AppSection.Periféricos, "Periféricos", "Almacenamiento USB", "Red");
                AssertTabHeaders<PerformanceCenterView>(content, mainVm, AppSection.Rendimiento,
                    "Rendimiento", "Benchmark", "Editor de perfiles", "Zona Gamer", "Gestión de procesos", "Servicios de Windows");
                AssertTabHeaders<ApplicationsCenterView>(content, mainVm, AppSection.Desinstalador,
                    "Instaladas", "Actualizaciones", "Inicio de Windows", "Bloatware potencial");
                AssertTabHeaders<MaintenanceCenterView>(content, mainVm, AppSection.Escaneo,
                    "Reparación y diagnóstico", "Seguridad y respaldo");
                var maintenanceCenter = FindVisualChild<MaintenanceCenterView>(content);
                Assert.NotNull(maintenanceCenter);
                var repairTabs = maintenanceCenter!.FindName("RepairTabs") as System.Windows.Controls.TabControl;
                var securityTabs = maintenanceCenter.FindName("SecurityTabs") as System.Windows.Controls.TabControl;
                Assert.NotNull(repairTabs);
                Assert.NotNull(securityTabs);
                Assert.Equal(new[] { "Escáner inteligente", "Reparación y diagnóstico", "Compatibilidad Windows 11", "Optimizaciones", "Mantenimiento avanzado" },
                    repairTabs!.Items.OfType<TabItem>().Select(item => item.Header?.ToString()));
                Assert.Equal(new[] { "Seguridad de Windows", "Privacidad", "Puntos de restauración", "Backup para formatear", "Post-formateo" },
                    securityTabs!.Items.OfType<TabItem>().Select(item => item.Header?.ToString()));
                AssertTabHeaders<ControlCenterView>(content, mainVm, AppSection.Herramientas,
                    "Historial y deshacer", "Informes y logs", "Herramientas internas", "Acerca de");

                mainVm.CurrentSection = AppSection.Rendimiento;
                content.UpdateLayout();
                PumpDispatcher();
                var performanceCenter = FindVisualChild<PerformanceCenterView>(content);
                Assert.NotNull(performanceCenter);
                var performanceTabs = performanceCenter!.FindName("ModuleTabs") as System.Windows.Controls.TabControl;
                Assert.NotNull(performanceTabs);
                performanceTabs!.SelectedIndex = 4;
                content.UpdateLayout();
                PumpDispatcher();

                var processManager = FindVisualChild<ProcessManagerView>(content);
                Assert.NotNull(processManager);
                var processList = FindVisualChildren<System.Windows.Controls.ListView>(processManager!).SingleOrDefault();
                Assert.NotNull(processList);
                var processColumns = Assert.IsType<GridView>(processList!.View).Columns;
                Assert.Contains(processColumns, column => column.Header?.ToString() == "Nombre");
                Assert.Contains(processColumns, column => column.Header?.ToString() == "CPU (%)");
                Assert.Contains(processColumns, column => column.Header?.ToString() == "Acciones");
                var columnHeaders = FindVisualChildren<GridViewColumnHeader>(processList).ToArray();
                Assert.NotEmpty(columnHeaders);
                var expectedHeaderBrush = app.FindResource("SurfaceElevatedBrush");
                Assert.All(columnHeaders.Take(processColumns.Count), header => Assert.Equal(expectedHeaderBrush, header.Background));
                Assert.True(processColumns.Sum(column => column.Width) <= processList.ActualWidth + 1);

                performanceTabs.SelectedIndex = 0;
                content.UpdateLayout();
                PumpDispatcher();
                var performanceView = FindVisualChild<RendimientoView>(content);
                Assert.NotNull(performanceView);
                var processGrid = FindVisualChildren<DataGrid>(performanceView!).SingleOrDefault();
                Assert.NotNull(processGrid);
                var performanceColumns = processGrid!.Columns;
                Assert.Contains(performanceColumns, column => column.Header?.ToString() == "Proceso" && column.Width.Value >= 200);
                Assert.Contains(performanceColumns, column => column.Header?.ToString() == "CPU");
                Assert.NotEmpty(FindVisualChildren<System.Windows.Controls.ProgressBar>(performanceView!));

                mainVm.CurrentSection = AppSection.Escaneo;
                content.UpdateLayout();
                PumpDispatcher();
                var scanner = FindVisualChild<SmartScannerView>(content);
                Assert.NotNull(scanner);
                var defaultComboBoxStyle = app.FindResource(typeof(System.Windows.Controls.ComboBox)) as Style;
                var scannerComboBoxes = FindVisualChildren<System.Windows.Controls.ComboBox>(scanner!).ToArray();
                Assert.NotEmpty(scannerComboBoxes);
                Assert.All(scannerComboBoxes, comboBox =>
                    Assert.Same(defaultComboBoxStyle, comboBox.Style?.BasedOn));

                mainVm.CurrentSection = AppSection.Dashboard;
                content.UpdateLayout();
                PumpDispatcher();
                var dashboard = FindVisualChild<DashboardOverviewView>(content);
                Assert.NotNull(dashboard);
                var statusCards = dashboard!.FindName("StatusCards") as UniformGrid;
                Assert.NotNull(statusCards);
                Assert.Equal(2, statusCards!.Columns);
                var diskHealthDetail = dashboard.FindName("DiskHealthDetailText") as TextBlock;
                Assert.NotNull(diskHealthDetail);
                Assert.Equal("DiskHealthDetail",
                    diskHealthDetail!.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path?.Path);
                var dashboardLabels = FindVisualChildren<TextBlock>(dashboard!)
                    .Select(textBlock => textBlock.Text)
                    .ToArray();
                Assert.Contains("Resumen de tu equipo", dashboardLabels);
                Assert.Contains(dashboardLabels, label =>
                    label.StartsWith("Atención recomendada", StringComparison.Ordinal)
                    || label.StartsWith("Todo en orden", StringComparison.Ordinal));
                Assert.Contains("Limpieza rápida", dashboardLabels);
                Assert.Contains("Programas de inicio", dashboardLabels);
                Assert.DoesNotContain("🔬 Salud de tu PC", dashboardLabels);

                // Minimum window size test (900x560)
                mainVm.CurrentSection = AppSection.Dashboard;
                content.UpdateLayout();
                PumpDispatcher(30);
                content.Measure(new System.Windows.Size(900, 560));
                content.Arrange(new Rect(0, 0, 900, 560));
                content.UpdateLayout();
                var rtbMin = new RenderTargetBitmap(900, 560, 96, 96, PixelFormats.Pbgra32);
                rtbMin.Render(content);
                using (var fs = File.Create(Path.Combine(screenshotDir, "ui_Dashboard_900x560.png")))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(rtbMin));
                    encoder.Save(fs);
                }

                mainWindow.AllowRealClose();
                mainWindow.Close();
                PumpDispatcher();
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
                bindingErrors = listener.Errors.ToList();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadException);
        Assert.Equal(expectedSectionCount, renderedSections.Count);
        Assert.True(bindingErrors.Count == 0,
            "WPF DataBinding errors detected:\n" + string.Join("\n", bindingErrors));
    }

    private static void PumpDispatcher(int waitMs = 30)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(waitMs)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class EmptyPeripheralDiagnosticService : IPeripheralDiagnosticService
    {
        public Task<IReadOnlyList<PeripheralDiagnostic>> GetDevicesAsync() =>
            Task.FromResult<IReadOnlyList<PeripheralDiagnostic>>(Array.Empty<PeripheralDiagnostic>());

        public Task<IReadOnlyList<UsbStorageDiagnostic>> GetUsbStorageDevicesAsync() =>
            Task.FromResult<IReadOnlyList<UsbStorageDiagnostic>>(Array.Empty<UsbStorageDiagnostic>());
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }

    private static void AssertTabHeaders<TCenter>(FrameworkElement root, MainViewModel viewModel, AppSection section, params string[] expectedHeaders)
        where TCenter : FrameworkElement
    {
        viewModel.CurrentSection = section;
        root.UpdateLayout();
        PumpDispatcher();

        var center = FindVisualChild<TCenter>(root);
        Assert.NotNull(center);

        var tabs = center!.FindName("ModuleTabs") as System.Windows.Controls.TabControl
                   ?? FindLogicalChild<System.Windows.Controls.TabControl>(center);
        Assert.NotNull(tabs);
        Assert.Equal(expectedHeaders, tabs!.Items.OfType<TabItem>().Select(item => item.Header?.ToString()));
    }

    private static T? FindLogicalChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependencyChild)
                continue;

            if (dependencyChild is T matchingElement)
                return matchingElement;

            var match = FindLogicalChild<T>(dependencyChild);
            if (match != null)
                return match;
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        if (parent is T matchingElement)
            return matchingElement;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            var match = FindVisualChild<T>(child);
            if (match != null)
                return match;
        }

        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        if (parent is T matchingElement)
            yield return matchingElement;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            foreach (var child in FindVisualChildren<T>(VisualTreeHelper.GetChild(parent, i)))
                yield return child;
        }
    }
}
