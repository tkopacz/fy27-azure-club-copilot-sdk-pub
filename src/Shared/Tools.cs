using System.ComponentModel;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace AzureClub.Shared;

/// <summary>Pomocnik definicji narzędzi: <c>CopilotTool.DefineTool</c> + <c>SkipPermission</c> dla narzędzi tylko do odczytu.</summary>
public static class Tools
{
    /// <param name="name">snake_case, bez polskich znaków</param>
    /// <param name="description">jedno zdanie po polsku</param>
    /// <param name="handler">delegat; opisy parametrów przez <see cref="DescriptionAttribute"/>; wynik możliwie krótki</param>
    /// <param name="readOnly">true = <c>SkipPermission</c> (bez pytania o zgodę); zapis wymaga zgody w <c>OnRequest</c></param>
    public static AIFunction Define(string name, string description, Delegate handler, bool readOnly = true) =>
        CopilotTool.DefineTool(
            handler,
            new CopilotToolOptions { SkipPermission = readOnly },
            new AIFunctionFactoryOptions { Name = name, Description = description, SerializerOptions = Json.Options });

    /// <summary>Wynik narzędzia jako zwięzły JSON (bez wcięć, polskie znaki bez ucieczki).</summary>
    public static string ResultJson<T>(T value) => Json.Serialize(value);
}
