using System.Globalization;
using System.Text;

using MagicBeauty.Store.Application.Common;
using MagicBeauty.Store.Contracts.Brands.Responses;

namespace MagicBeauty.Store.Integrations.Alegra.Sync;

/// <summary>
/// Alegra no trae la marca, pero sus nombres la llevan al final ("LIP GLOSS SWEET CREAMY
/// TRENDY", "SHAMPOO LECHE Y PROTEINA CLICK HAIR"). La marca de un producto es la marca
/// activa de la tienda con la que termina su nombre en Alegra; si terminan en dos (HAIR y
/// MAGIC HAIR), gana la mas larga. Sin coincidencia, la marca de la tienda no se toca.
/// </summary>
internal sealed class AlegraBrandMatcher
{
    private readonly List<(BrandDto Brand, string[] Words)> brands;

    public AlegraBrandMatcher(IEnumerable<BrandDto> brands)
    {
        this.brands = brands
            // El comodin "Sin marca" no es una marca: nunca se asigna.
            .Where(brand => brand.IsActive && !Slugs.IsNoBrandPlaceholder(brand.Name))
            .Select(brand => (brand, Words(brand.Name)))
            .Where(entry => entry.Item2.Length > 0)
            .ToList();
    }

    /// <summary>Marca con la que termina el nombre; null si ninguna o si dos empatan.</summary>
    public BrandDto? Match(string? productName)
    {
        var words = Words(productName);
        if (words.Length == 0)
        {
            return null;
        }

        var matches = brands
            .Where(entry => entry.Words.Length <= words.Length && words.AsSpan(words.Length - entry.Words.Length).SequenceEqual(entry.Words))
            .GroupBy(entry => entry.Words.Length)
            .OrderByDescending(group => group.Key)
            .FirstOrDefault()
            ?.Select(entry => entry.Brand)
            .DistinctBy(brand => brand.Id)
            .ToList();

        // Dos marcas distintas con el mismo nombre: no se adivina.
        return matches is [var only] ? only : null;
    }

    /// <summary>Palabras en mayusculas, sin tildes ni signos: "L.A. Colors" → ["L", "A", "COLORS"].</summary>
    private static string[] Words(string? value)
    {
        var decomposed = (value ?? string.Empty).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.IsLetterOrDigit(character) ? char.ToUpperInvariant(character) : ' ');
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Mismo nombre para efectos de la foto: sin tildes, signos ni mayusculas
    /// ("Lip oil coconut" = "LIP OIL COCONUT").
    /// </summary>
    public static bool SameName(string? left, string? right) =>
        Words(left).SequenceEqual(Words(right));
}
