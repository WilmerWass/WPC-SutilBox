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
        public string SettingsUri => Category switch
        {
            "Teclado" => "ms-settings:typing",
            "Mouse" => "ms-settings:mousetouchpad",
            "Pantalla" => "ms-settings:display",
            "Audio" => "ms-settings:sound",
            _ => "ms-settings:devices"
        };
        public string TroubleshooterUri => "ms-settings:troubleshoot";
        public string Description => Category switch
        {
            "Teclado" => "Pulsa las teclas y comprueba cuáles quedan iluminadas.",
            "Mouse" => "Comprueba los botones, la rueda y el movimiento del puntero.",
            "Pantalla" => "Muestra cinco colores a pantalla completa, tres segundos cada uno.",
            "Audio" => "Prueba por separado los canales izquierdo y derecho.",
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
