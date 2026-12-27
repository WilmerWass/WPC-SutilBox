using System.Collections.Generic;

namespace Wpc_SutilBox.Models;

/// <summary>Resolves legacy section identifiers to their canonical destination.</summary>
public static class AppSectionRoutes
{
    private static readonly IReadOnlyDictionary<AppSection, AppSection> Aliases =
        new Dictionary<AppSection, AppSection>
        {
            [AppSection.VerificarUSB] = AppSection.Periféricos,
            [AppSection.ArchivosDuplicados] = AppSection.SaludDiscos,
            [AppSection.Limpieza] = AppSection.SaludDiscos,
            [AppSection.MapaEspacio] = AppSection.SaludDiscos,
            [AppSection.Almacenamiento] = AppSection.SaludDiscos,
            [AppSection.ProgramasInstalar] = AppSection.ProgramasActualizar,
            [AppSection.Bloatware] = AppSection.Desinstalador,
            [AppSection.Red] = AppSection.TestRed,
            [AppSection.Hardware] = AppSection.RevisarPC,
            [AppSection.Escala] = AppSection.Configuracion
        };

    public static AppSection Canonicalize(AppSection section) =>
        Aliases.TryGetValue(section, out var destination) ? destination : section;

    public static int GetStorageTabIndex(AppSection section) => section switch
    {
        AppSection.Limpieza or AppSection.ArchivosDuplicados => 1,
        _ => 0
    };

    public static int GetConnectionsTabIndex(AppSection section) => section switch
    {
        AppSection.VerificarUSB => 1,
        AppSection.TestRed or AppSection.Red => 2,
        _ => 0
    };
}
