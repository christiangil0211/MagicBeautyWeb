using System.Net;

namespace MagicBeauty.Store.Integrations.Alegra.Client;

/// <summary>Descarga las fotos de los items de Alegra (URLs publicas firmadas).</summary>
public interface IAlegraImageDownloader
{
    /// <summary>Contenido completo en memoria, como mucho <paramref name="maxBytes"/>.</summary>
    Task<MemoryStream> DownloadAsync(string url, long maxBytes, CancellationToken cancellationToken);
}

/// <summary>Una foto de Alegra no se pudo descargar; el mensaje se puede mostrar al administrador.</summary>
public sealed class AlegraImageDownloadException(string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>La URL ya no sirve (vencida o sin permiso): una URL nueva del detalle puede funcionar.</summary>
    public bool Expired { get; init; }
}

/// <summary>
/// Usa un <see cref="HttpClient"/> propio, <b>sin</b> las credenciales de Alegra: las fotos
/// viven en otro dominio (almacenamiento de Alegra) y no deben recibir el token.
/// </summary>
public sealed class AlegraImageDownloader(HttpClient httpClient) : IAlegraImageDownloader
{
    public async Task<MemoryStream> DownloadAsync(string url, long maxBytes, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new AlegraImageDownloadException("La foto de Alegra no tiene una dirección válida.");
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AlegraImageDownloadException("La foto de Alegra tardó demasiado en descargarse.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new AlegraImageDownloadException("No se pudo descargar la foto de Alegra.", exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new AlegraImageDownloadException($"Alegra no entregó la foto (HTTP {(int)response.StatusCode}).")
                {
                    Expired = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                        or HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.BadRequest
                };
            }

            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new AlegraImageDownloadException(TooBig(maxBytes));
            }

            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new MemoryStream();
                var chunk = new byte[81_920];
                int read;
                while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
                {
                    if (buffer.Length + read > maxBytes)
                    {
                        await buffer.DisposeAsync();
                        throw new AlegraImageDownloadException(TooBig(maxBytes));
                    }

                    buffer.Write(chunk, 0, read);
                }

                if (buffer.Length == 0)
                {
                    await buffer.DisposeAsync();
                    throw new AlegraImageDownloadException("La foto de Alegra llegó vacía.");
                }

                buffer.Position = 0;
                return buffer;
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AlegraImageDownloadException("La foto de Alegra tardó demasiado en descargarse.", exception);
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException)
            {
                throw new AlegraImageDownloadException("Se cortó la descarga de la foto de Alegra.", exception);
            }
        }
    }

    private static string TooBig(long maxBytes) =>
        $"La foto de Alegra pesa más de {maxBytes / (1024 * 1024)} MB.";
}
