using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Establishments.Branches;

public sealed class BranchImage : Entity<BranchImageId>, IAuditableEntity
{
    public const int UrlMaxLength = 500;
    public const int FileNameMaxLength = 255;
    public const int AlternativeTextMaxLength = 500;
    public const int StorageKeyMaxLength = 300;
    public const int MimeTypeMaxLength = 100;

    private static readonly string[] DangerousSchemes =
        ["javascript:", "data:", "vbscript:", "file:"];

    private static readonly char[] DirectorySeparators = ['/', '\\'];

    private static readonly string[] AllowedMimeTypes =
        ["image/jpeg", "image/png", "image/webp"];

    public EstablishmentBranchId BranchId { get; private set; }
    public string Url { get; private set; } = null!;

    /// <summary>
    /// Clave relativa del archivo en el almacenamiento propio. Es <c>null</c> cuando la imagen
    /// referencia una URL externa registrada por el endpoint JSON.
    /// </summary>
    public string? StorageKey { get; private set; }

    /// <summary>Tipo MIME detectado por el servidor al cargar el archivo; <c>null</c> en URLs externas.</summary>
    public string? MimeType { get; private set; }
    public string FileName { get; private set; } = null!;
    public string? AlternativeText { get; private set; }
    public bool IsPrimary { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public void SetCreatedAtUtc(DateTime value) => CreatedAtUtc = value;
    public void SetUpdatedAtUtc(DateTime value) => UpdatedAtUtc = value;

    private BranchImage() { }

    private BranchImage(
        BranchImageId id,
        EstablishmentBranchId branchId,
        string url,
        string fileName,
        string? alternativeText,
        bool isPrimary,
        int sortOrder,
        string? storageKey,
        string? mimeType)
        : base(id)
    {
        BranchId = branchId;
        Url = url;
        StorageKey = storageKey;
        MimeType = mimeType;
        FileName = fileName;
        AlternativeText = alternativeText;
        IsPrimary = isPrimary;
        SortOrder = sortOrder;
        IsActive = true;
    }

    public static BranchImage Create(
        BranchImageId id,
        EstablishmentBranchId branchId,
        string url,
        string fileName,
        string? alternativeText,
        bool isPrimary,
        int sortOrder,
        string? storageKey = null,
        string? mimeType = null)
    {
        ValidateBranchId(branchId);

        string normalizedUrl = NormalizeUrl(url);
        ValidateUrl(normalizedUrl);

        string normalizedFileName = NormalizeFileName(fileName);
        ValidateFileName(normalizedFileName);

        string? normalizedAltText = NormalizeAlternativeText(alternativeText);
        ValidateAlternativeText(normalizedAltText);

        ValidateSortOrder(sortOrder);

        ValidateStoredFile(storageKey, mimeType);

        return new BranchImage(
            id, branchId, normalizedUrl, normalizedFileName,
            normalizedAltText, isPrimary, sortOrder, storageKey, mimeType);
    }

    public void UpdateMetadata(
        string url,
        string fileName,
        string? alternativeText,
        int sortOrder)
    {
        string normalizedUrl = NormalizeUrl(url);
        ValidateUrl(normalizedUrl);

        string normalizedFileName = NormalizeFileName(fileName);
        ValidateFileName(normalizedFileName);

        string? normalizedAltText = NormalizeAlternativeText(alternativeText);
        ValidateAlternativeText(normalizedAltText);

        ValidateSortOrder(sortOrder);

        // Si la URL deja de ser la del archivo almacenado, la clave ya no describe la imagen.
        if (!string.Equals(normalizedUrl, Url, StringComparison.Ordinal))
        {
            StorageKey = null;
            MimeType = null;
        }

        Url = normalizedUrl;
        FileName = normalizedFileName;
        AlternativeText = normalizedAltText;
        SortOrder = sortOrder;
    }

    public void SetAsPrimary()
    {
        if (!IsActive)
        {
            throw new EstablishmentBranchException(
                "Una imagen inactiva no puede ser la imagen principal.");
        }

        IsPrimary = true;
    }

    public void UnsetPrimary()
    {
        IsPrimary = false;
    }

    public void Activate()
    {
        IsActive = true;
    }

    public void Deactivate()
    {
        if (IsPrimary)
        {
            IsPrimary = false;
        }

        IsActive = false;
    }

    public static string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        return url.Trim();
    }

    public static string NormalizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        return fileName.Trim();
    }

    public static string? NormalizeAlternativeText(string? alternativeText)
    {
        if (string.IsNullOrWhiteSpace(alternativeText))
        {
            return null;
        }

        return alternativeText.Trim();
    }

    private static void ValidateBranchId(EstablishmentBranchId branchId)
    {
        if (branchId.Value == Guid.Empty)
        {
            throw new EstablishmentBranchException("La sede de la imagen es obligatoria.");
        }
    }

    private static void ValidateUrl(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            throw new EstablishmentBranchException("La URL de la imagen es obligatoria.");
        }

        if (url.Length > UrlMaxLength)
        {
            throw new EstablishmentBranchException(
                $"La URL de la imagen no puede superar los {UrlMaxLength} caracteres.");
        }

        string lowerUrl = url.ToLowerInvariant();
        foreach (string scheme in DangerousSchemes)
        {
            if (lowerUrl.StartsWith(scheme, StringComparison.Ordinal))
            {
                throw new EstablishmentBranchException(
                    $"La URL contiene un esquema no permitido: {scheme.TrimEnd(':')}.");
            }
        }
    }

    private static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            throw new EstablishmentBranchException(
                "El nombre del archivo es obligatorio.");
        }

        if (fileName.Length > FileNameMaxLength)
        {
            throw new EstablishmentBranchException(
                $"El nombre del archivo no puede superar los {FileNameMaxLength} caracteres.");
        }

        if (fileName.Contains("../", StringComparison.Ordinal) ||
            fileName.Contains("..\\", StringComparison.Ordinal))
        {
            throw new EstablishmentBranchException(
                "El nombre del archivo no puede contener secuencias de navegación de directorio.");
        }

        if (fileName.IndexOfAny(DirectorySeparators) >= 0)
        {
            throw new EstablishmentBranchException(
                "El nombre del archivo no puede contener separadores de directorio.");
        }
    }

    private static void ValidateAlternativeText(string? alternativeText)
    {
        if (alternativeText is not null && alternativeText.Length > AlternativeTextMaxLength)
        {
            throw new EstablishmentBranchException(
                $"El texto alternativo no puede superar los {AlternativeTextMaxLength} caracteres.");
        }
    }

    /// <summary>
    /// Valida la clave de almacenamiento y el tipo MIME de un archivo propio. Ambos van juntos o
    /// ninguno: una URL externa no tiene ninguno de los dos.
    /// </summary>
    private static void ValidateStoredFile(string? storageKey, string? mimeType)
    {
        if (storageKey is null && mimeType is null)
        {
            return;
        }

        if (storageKey is null || mimeType is null)
        {
            throw new EstablishmentBranchException(
                "La clave de almacenamiento y el tipo MIME deben informarse juntos.");
        }

        ValidateStorageKey(storageKey);

        if (!AllowedMimeTypes.Contains(mimeType, StringComparer.Ordinal))
        {
            throw new EstablishmentBranchException(
                "El tipo MIME de la imagen no está permitido.");
        }
    }

    /// <summary>
    /// Una clave de almacenamiento es una ruta relativa de segmentos simples. No puede salir del
    /// directorio de almacenamiento, ni ser absoluta, ni contener separadores de Windows.
    /// </summary>
    public static void ValidateStorageKey(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey) || storageKey.Length > StorageKeyMaxLength)
        {
            throw new EstablishmentBranchException(
                $"La clave de almacenamiento es obligatoria y no puede superar los {StorageKeyMaxLength} caracteres.");
        }

        string[] segments = storageKey.Split('/');

        foreach (string segment in segments)
        {
            bool valid = segment.Length > 0
                && segment[0] != '.'
                && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                && !segment.Contains("..", StringComparison.Ordinal);

            if (!valid)
            {
                throw new EstablishmentBranchException(
                    "La clave de almacenamiento contiene segmentos no permitidos.");
            }
        }
    }

    private static void ValidateSortOrder(int sortOrder)
    {
        if (sortOrder < 0)
        {
            throw new EstablishmentBranchException(
                "El orden de la imagen no puede ser negativo.");
        }
    }
}
