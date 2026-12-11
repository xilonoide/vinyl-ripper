using System.Text.Json;
using System.Text.Json.Serialization;

namespace VinylRipper.Configuration;

/// <summary>
/// Carga y guarda un objeto en un archivo JSON. El guardado es atómico (escribe a un temporal y
/// renombra) y se serializa con un lock para que los guardados "a cada cambio" desde la UI no se
/// pisen entre sí. Un archivo corrupto se aparta (<c>.corrupt</c>) y se empieza de cero.
/// </summary>
public sealed class JsonFileStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly object _gate = new();

    public JsonFileStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    public T Load()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
                return new T();

            try
            {
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? new T();
            }
            catch (JsonException)
            {
                // Archivo corrupto: lo apartamos y empezamos de cero en vez de reventar al arrancar.
                File.Move(FilePath, FilePath + ".corrupt", overwrite: true);
                return new T();
            }
        }
    }

    /// <summary>Intentos de guardado antes de rendirse (~1,5 s en total en el peor caso).</summary>
    internal const int SaveAttempts = 8;

    public void Save(T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(value, JsonOptions);
            var tmp = FilePath + ".tmp";

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, FilePath, overwrite: true);
                    return;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < SaveAttempts)
                {
                    // Un antivirus o el indexador de Windows abre un instante el archivo recién escrito
                    // para analizarlo; mientras lo tiene abierto, renombrar encima da "Access denied".
                    Thread.Sleep(RetryDelay(attempt));
                }
            }
        }
    }

    /// <summary>25, 50, 100, 200, 400, 400… ms.</summary>
    internal static TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(400, 25 * (1 << Math.Min(attempt - 1, 4))));
}
