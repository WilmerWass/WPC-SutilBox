using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Input;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.ViewModels
{
    public sealed class PeripheralDiagnosticsViewModel : ViewModelBase
    {
        private readonly IPeripheralDiagnosticService _service;
        private readonly ILogService _logService;
        private bool _isBusy;
        private bool _isTesting;
        private bool _testAll;
        private int _testIndex;
        private string _statusMessage = "Usa Actualizar para consultar los dispositivos Plug and Play.";
        private string _activeTestCategory = string.Empty;
        private string _testInstruction = string.Empty;
        private string _lastKey = "Ninguna";
        private string _observedKeys = string.Empty;
        private int _leftClicks;
        private int _rightClicks;
        private int _middleClicks;
        private int _extraClicks;
        private int _wheelSteps;
        private int _pointerMoves;
        private bool _isLeftMouseButtonPressed;
        private bool _isRightMouseButtonPressed;
        private bool _isMiddleMouseButtonPressed;
        private bool _isPlayingAudioTest;
        private string _activeAudioChannel = string.Empty;
        private string[] _testQueue = Array.Empty<string>();
        private int _problemCount;
        private int _informationalDeviceCount;

        public ObservableCollection<PeripheralTestTarget> TestTargets { get; } = new();
        public ObservableCollection<string> TestResults { get; } = new();
        public ObservableCollection<ObservableCollection<PeripheralTestKey>> KeyboardRows { get; } = CreateKeyboardRows();
        public int AvailableTestCount => TestTargets.Count;
        public int ProblemCount { get => _problemCount; private set => SetProperty(ref _problemCount, value); }
        public int InformationalDeviceCount { get => _informationalDeviceCount; private set => SetProperty(ref _informationalDeviceCount, value); }
        public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
        public bool IsTesting
        {
            get => _isTesting;
            private set
            {
                if (SetProperty(ref _isTesting, value))
                {
                    OnPropertyChanged(nameof(IsTestingKeyboard));
                    OnPropertyChanged(nameof(IsTestingMouse));
                    OnPropertyChanged(nameof(IsTestingScreen));
                    OnPropertyChanged(nameof(IsTestingAudio));
                }
            }
        }
        public bool IsTestingKeyboard => IsTesting && ActiveTestCategory == "Teclado";
        public bool IsTestingMouse => IsTesting && ActiveTestCategory == "Mouse";
        public bool IsTestingScreen => IsTesting && ActiveTestCategory == "Pantalla";
        public bool IsTestingAudio => IsTesting && ActiveTestCategory == "Audio";
        public bool IsLeftMouseButtonPressed { get => _isLeftMouseButtonPressed; private set => SetProperty(ref _isLeftMouseButtonPressed, value); }
        public bool IsRightMouseButtonPressed { get => _isRightMouseButtonPressed; private set => SetProperty(ref _isRightMouseButtonPressed, value); }
        public bool IsMiddleMouseButtonPressed { get => _isMiddleMouseButtonPressed; private set => SetProperty(ref _isMiddleMouseButtonPressed, value); }
        public bool IsPlayingAudioTest { get => _isPlayingAudioTest; private set => SetProperty(ref _isPlayingAudioTest, value); }
        public bool IsTestingLeftSpeaker => IsPlayingAudioTest && ActiveAudioChannel == "Izquierdo";
        public bool IsTestingRightSpeaker => IsPlayingAudioTest && ActiveAudioChannel == "Derecho";
        public string ActiveAudioChannel
        {
            get => _activeAudioChannel;
            private set
            {
                if (SetProperty(ref _activeAudioChannel, value))
                {
                    OnPropertyChanged(nameof(IsTestingLeftSpeaker));
                    OnPropertyChanged(nameof(IsTestingRightSpeaker));
                }
            }
        }
        public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
        public string ActiveTestCategory { get => _activeTestCategory; private set
            {
                if (SetProperty(ref _activeTestCategory, value))
                {
                    OnPropertyChanged(nameof(IsTestingKeyboard));
                    OnPropertyChanged(nameof(IsTestingMouse));
                    OnPropertyChanged(nameof(IsTestingScreen));
                    OnPropertyChanged(nameof(IsTestingAudio));
                }
            }
        }
        public string TestInstruction { get => _testInstruction; private set => SetProperty(ref _testInstruction, value); }
        public string LastKey { get => _lastKey; private set => SetProperty(ref _lastKey, value); }
        public string ObservedKeys { get => _observedKeys; private set => SetProperty(ref _observedKeys, value); }
        public int LeftClicks { get => _leftClicks; private set => SetProperty(ref _leftClicks, value); }
        public int RightClicks { get => _rightClicks; private set => SetProperty(ref _rightClicks, value); }
        public int MiddleClicks { get => _middleClicks; private set => SetProperty(ref _middleClicks, value); }
        public int ExtraClicks { get => _extraClicks; private set => SetProperty(ref _extraClicks, value); }
        public int WheelSteps { get => _wheelSteps; private set => SetProperty(ref _wheelSteps, value); }
        public int PointerMoves { get => _pointerMoves; private set => SetProperty(ref _pointerMoves, value); }
        public ICommand RefreshCommand { get; }
        public ICommand TestAllCommand { get; }
        public ICommand TestCategoryCommand { get; }
        public ICommand MarkTestPassedCommand { get; }
        public ICommand MarkTestFailedCommand { get; }
        public ICommand PlayTestToneCommand { get; }
        public ICommand PlayLeftSpeakerTestCommand { get; }
        public ICommand PlayRightSpeakerTestCommand { get; }
        public ICommand OpenDeviceSettingsCommand { get; }
        public ICommand OpenTroubleshooterCommand { get; }

        public PeripheralDiagnosticsViewModel(IPeripheralDiagnosticService service, ILogService logService)
        {
            _service = service;
            _logService = logService;
            RefreshCommand = new AsyncRelayCommand(_ => RefreshAsync());
            TestAllCommand = new RelayCommand(_ => StartAllTests());
            TestCategoryCommand = new RelayCommand(category => StartCategoryTest(category as string));
            MarkTestPassedCommand = new RelayCommand(_ => CompleteTest(passed: true));
            MarkTestFailedCommand = new RelayCommand(_ => CompleteTest(passed: false));
            PlayTestToneCommand = new AsyncRelayCommand(_ => PlaySpeakerTestAsync(leftChannel: true));
            PlayLeftSpeakerTestCommand = new AsyncRelayCommand(_ => PlaySpeakerTestAsync(leftChannel: true));
            PlayRightSpeakerTestCommand = new AsyncRelayCommand(_ => PlaySpeakerTestAsync(leftChannel: false));
            OpenDeviceSettingsCommand = new RelayCommand(category => OpenWindowsSettings(category as string, troubleshooter: false));
            OpenTroubleshooterCommand = new RelayCommand(category => OpenWindowsSettings(category as string, troubleshooter: true));
        }

        public async Task OnNavigatedToAsync() => await RefreshAsync();

        public async Task RefreshAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            StatusMessage = "Preparando pruebas disponibles y el inventario informativo...";
            try
            {
                var devices = await _service.GetDevicesAsync();
                TestTargets.Clear();
                foreach (var category in devices
                    .Where(device => device.SupportsInteractiveTest)
                    .Select(device => device.Category)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(category => category, StringComparer.CurrentCultureIgnoreCase))
                {
                    TestTargets.Add(new PeripheralTestTarget { Category = category });
                }
                OnPropertyChanged(nameof(AvailableTestCount));

                InformationalDeviceCount = devices.Count(device => !device.SupportsInteractiveTest);
                ProblemCount = devices.Count(HasProblem);

                StatusMessage = $"{AvailableTestCount} pruebas interactivas disponibles · {ProblemCount} dispositivos con incidencias PnP. " +
                    $"{InformationalDeviceCount} dispositivos informativos en Controladores; no se repiten pruebas por dispositivo.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error al consultar dispositivos: {ex.Message}";
                _logService.Error("Error al actualizar el diagnóstico de periféricos", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void RecordKey(string key)
        {
            if (!IsTestingKeyboard || string.IsNullOrWhiteSpace(key))
                return;

            LastKey = key;
            var keyboardKey = KeyboardRows.SelectMany(row => row)
                .FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (keyboardKey != null)
                keyboardKey.IsObserved = true;

            var keys = ObservedKeys.Split(" · ", StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                keys.Add(key);
            ObservedKeys = string.Join(" · ", keys);
        }

        public void RecordMouseButton(string button)
        {
            if (!IsTestingMouse) return;
            switch (button)
            {
                case "Izquierdo": LeftClicks++; IsLeftMouseButtonPressed = true; break;
                case "Derecho": RightClicks++; IsRightMouseButtonPressed = true; break;
                case "Central": MiddleClicks++; IsMiddleMouseButtonPressed = true; break;
                case "Adicional": ExtraClicks++; break;
            }
        }

        public void ReleaseMouseButton(string button)
        {
            switch (button)
            {
                case "Izquierdo": IsLeftMouseButtonPressed = false; break;
                case "Derecho": IsRightMouseButtonPressed = false; break;
                case "Central": IsMiddleMouseButtonPressed = false; break;
            }
        }

        public void RecordMouseWheel()
        {
            if (IsTestingMouse) WheelSteps++;
        }

        public void RecordPointerMove()
        {
            if (IsTestingMouse) PointerMoves++;
        }

        private void StartAllTests()
        {
            var supported = TestTargets.Select(target => target.Category).ToArray();
            if (supported.Length == 0)
            {
                StatusMessage = "Windows no detectó teclado, mouse, pantalla o audio que puedan probarse interactivamente.";
                return;
            }

            _testQueue = supported;
            _testIndex = 0;
            _testAll = true;
            StartCurrentTest();
        }

        private void StartCategoryTest(string? category)
        {
            if (string.IsNullOrWhiteSpace(category)
                || !TestTargets.Any(target => string.Equals(target.Category, category, StringComparison.OrdinalIgnoreCase)))
            {
                StatusMessage = "La categoría seleccionada no tiene una prueba interactiva disponible.";
                return;
            }

            _testQueue = [category];
            _testIndex = 0;
            _testAll = false;
            StartCurrentTest();
        }

        private void StartCurrentTest()
        {
            if (_testIndex >= _testQueue.Length)
            {
                IsTesting = false;
                ActiveTestCategory = string.Empty;
                _testAll = false;
                StatusMessage = "Prueba secuencial terminada. Consulta los resultados y los estados PnP.";
                return;
            }

            ActiveTestCategory = _testQueue[_testIndex];
            IsTesting = true;
            ResetCounters();
            TestInstruction = ActiveTestCategory switch
            {
                "Teclado" => "Haz clic en el teclado y pulsa las teclas. Cada tecla probada queda iluminada en verde; el campo de observación sigue visible.",
                "Mouse" => "Pulsa los botones sobre el dibujo del mouse, gira la rueda y mueve el puntero por el área de prueba.",
                "Pantalla" => "La prueba pasa a pantalla completa y muestra blanco, negro, rojo, verde y azul durante tres segundos cada uno.",
                "Audio" => "Pulsa cada altavoz por separado. El tono se envía solo al canal izquierdo o derecho de la salida predeterminada.",
                _ => string.Empty
            };
            StatusMessage = _testAll
                ? $"Prueba {_testIndex + 1} de {_testQueue.Length}: {ActiveTestCategory}."
                : $"Prueba individual: {ActiveTestCategory}.";
        }

        private void CompleteTest(bool passed)
        {
            if (!IsTesting) return;
            string category = ActiveTestCategory;
            string detail = category switch
            {
                "Teclado" => $" · {ObservedKeys.Split(" · ", StringSplitOptions.RemoveEmptyEntries).Length} teclas observadas",
                "Mouse" => $" · clics I/D/C/adicionales: {LeftClicks}/{RightClicks}/{MiddleClicks}/{ExtraClicks}, rueda: {WheelSteps}, movimientos: {PointerMoves}",
                "Pantalla" => " · colores: blanco, negro, rojo, verde y azul",
                _ => string.Empty
            };
            TestResults.Insert(0, $"{DateTime.Now:HH:mm:ss} · {category}: {(passed ? "Correcto" : "Falló")}{detail}");
            while (TestResults.Count > 10)
                TestResults.RemoveAt(TestResults.Count - 1);

            _testIndex++;
            if (_testAll)
                StartCurrentTest();
            else
            {
                IsTesting = false;
                ActiveTestCategory = string.Empty;
                StatusMessage = $"Prueba de {category} {(passed ? "registrada como correcta." : "registrada con fallo.")}";
            }
        }

        private async Task PlaySpeakerTestAsync(bool leftChannel)
        {
            if (!IsTestingAudio || IsPlayingAudioTest)
                return;

            IsPlayingAudioTest = true;
            ActiveAudioChannel = leftChannel ? "Izquierdo" : "Derecho";
            StatusMessage = leftChannel ? "Probando el altavoz izquierdo..." : "Probando el altavoz derecho...";
            try
            {
                byte[] wav = CreateStereoTestTone(leftChannel ? 440 : 660, leftChannel);
                await Task.Run(() =>
                {
                    using var stream = new MemoryStream(wav);
                    using var player = new SoundPlayer(stream);
                    player.Load();
                    player.PlaySync();
                });
                StatusMessage = leftChannel
                    ? "Tono izquierdo reproducido; comprueba que solo suene el altavoz izquierdo."
                    : "Tono derecho reproducido; comprueba que solo suene el altavoz derecho.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"No se pudo reproducir el tono: {ex.Message}";
                _logService.Error("Error al reproducir el tono de prueba de audio", ex);
            }
            finally
            {
                IsPlayingAudioTest = false;
                ActiveAudioChannel = string.Empty;
            }
        }

        private static byte[] CreateStereoTestTone(int frequency, bool leftChannel)
        {
            const int sampleRate = 44100;
            const short channels = 2;
            const short bitsPerSample = 16;
            const int durationMilliseconds = 700;
            int sampleCount = sampleRate * durationMilliseconds / 1000;
            int dataLength = sampleCount * channels * (bitsPerSample / 8);

            using var stream = new MemoryStream(44 + dataLength);
            using var writer = new BinaryWriter(stream);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataLength);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * channels * bitsPerSample / 8);
            writer.Write((short)(channels * bitsPerSample / 8));
            writer.Write(bitsPerSample);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(dataLength);

            for (int sample = 0; sample < sampleCount; sample++)
            {
                short value = (short)(Math.Sin(2 * Math.PI * frequency * sample / sampleRate) * short.MaxValue * 0.2);
                writer.Write(leftChannel ? value : (short)0);
                writer.Write(leftChannel ? (short)0 : value);
            }

            return stream.ToArray();
        }

        private void OpenWindowsSettings(string? category, bool troubleshooter)
        {
            string target = troubleshooter
                ? "ms-settings:troubleshoot"
                : TestTargets.FirstOrDefault(item => item.Category == category)?.SettingsUri ?? "ms-settings:devices";
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                StatusMessage = $"No se pudo abrir Configuración de Windows: {ex.Message}";
                _logService.Error("Error al abrir Configuración de Windows desde las pruebas de periféricos", ex);
            }
        }

        private static ObservableCollection<ObservableCollection<PeripheralTestKey>> CreateKeyboardRows()
        {
            static PeripheralTestKey Key(string key, string label, double width = 38) => new(key, label, width);
            return
            [
                [Key("Escape", "Esc", 42), Key("F1", "F1"), Key("F2", "F2"), Key("F3", "F3"), Key("F4", "F4"),
                 Key("F5", "F5"), Key("F6", "F6"), Key("F7", "F7"), Key("F8", "F8"), Key("F9", "F9"),
                 Key("F10", "F10"), Key("F11", "F11"), Key("F12", "F12")],
                [Key("Oem3", "º"), Key("D1", "1"), Key("D2", "2"), Key("D3", "3"), Key("D4", "4"), Key("D5", "5"),
                 Key("D6", "6"), Key("D7", "7"), Key("D8", "8"), Key("D9", "9"), Key("D0", "0"),
                 Key("OemMinus", "-"), Key("OemPlus", "+"), Key("Back", "Retroceso", 88)],
                [Key("Tab", "Tab", 58), Key("Q", "Q"), Key("W", "W"), Key("E", "E"), Key("R", "R"), Key("T", "T"),
                 Key("Y", "Y"), Key("U", "U"), Key("I", "I"), Key("O", "O"), Key("P", "P"),
                 Key("OemOpenBrackets", "["), Key("OemCloseBrackets", "]"), Key("OemPipe", "\\")],
                [Key("CapsLock", "Bloq Mayús", 76), Key("A", "A"), Key("S", "S"), Key("D", "D"), Key("F", "F"),
                 Key("G", "G"), Key("H", "H"), Key("J", "J"), Key("K", "K"), Key("L", "L"),
                 Key("OemSemicolon", ";"), Key("OemQuotes", "'"), Key("Return", "Entrar", 74)],
                [Key("LeftShift", "Mayús", 92), Key("Z", "Z"), Key("X", "X"), Key("C", "C"), Key("V", "V"),
                 Key("B", "B"), Key("N", "N"), Key("M", "M"), Key("OemComma", ","), Key("OemPeriod", "."),
                 Key("OemQuestion", "/"), Key("RightShift", "Mayús", 92)],
                [Key("LeftCtrl", "Ctrl", 54), Key("LWin", "Win", 44), Key("LeftAlt", "Alt", 48),
                 Key("Space", "Espacio", 260), Key("RightAlt", "Alt Gr", 54), Key("RWin", "Win", 44),
                 Key("Apps", "Menú", 46), Key("RightCtrl", "Ctrl", 54)]
            ];
        }

        private void ResetCounters()
        {
            LastKey = "Ninguna";
            ObservedKeys = string.Empty;
            foreach (var key in KeyboardRows.SelectMany(row => row))
                key.IsObserved = false;
            LeftClicks = 0;
            RightClicks = 0;
            MiddleClicks = 0;
            ExtraClicks = 0;
            WheelSteps = 0;
            PointerMoves = 0;
            IsLeftMouseButtonPressed = false;
            IsRightMouseButtonPressed = false;
            IsMiddleMouseButtonPressed = false;
        }

        private static bool HasProblem(PeripheralDiagnostic device) =>
            !device.Status.Equals("Correcto", StringComparison.OrdinalIgnoreCase)
            && !device.Status.Equals("OK", StringComparison.OrdinalIgnoreCase);
    }

    public sealed class PeripheralTestKey : ViewModelBase
    {
        private bool _isObserved;

        public PeripheralTestKey(string key, string label, double width)
        {
            Key = key;
            Label = label;
            Width = width;
        }

        public string Key { get; }
        public string Label { get; }
        public double Width { get; }
        public bool IsObserved { get => _isObserved; set => SetProperty(ref _isObserved, value); }
    }
}
