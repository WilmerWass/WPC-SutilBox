using System;

namespace Wpc_SutilBox.Models
{
    public sealed class PeripheralDiagnostic
    {
        public string Category { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Manufacturer { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public string DeviceId { get; init; } = string.Empty;
        public bool SupportsInteractiveTest =>
            Category.Equals("Teclado", StringComparison.OrdinalIgnoreCase)
            || Category.Equals("Mouse", StringComparison.OrdinalIgnoreCase)
            || Category.Equals("Pantalla", StringComparison.OrdinalIgnoreCase)
            || Category.Equals("Audio", StringComparison.OrdinalIgnoreCase);
    }

    public sealed class PeripheralTestTarget
    {
        public string Category { get; init; } = string.Empty;
        public string Title => Category switch
        {
            "Audio" => "Salida de audio",
            _ => Category
        };
        public string Description => Category switch
        {
            "Teclado" => "Captura teclas observadas en la aplicación; no guarda lo que escribes.",
            "Mouse" => "Comprueba botones, movimiento y rueda mediante eventos del equipo.",
            "Pantalla" => "Muestra patrones de color para inspección visual.",
            "Audio" => "Reproduce un tono por la salida de audio predeterminada.",
            _ => string.Empty
        };
    }

    public sealed class UsbStorageDiagnostic
    {
        public string Model { get; init; } = string.Empty;
        public string Capacity { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public string DeviceId { get; init; } = string.Empty;
    }
}
