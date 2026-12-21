using Lyria.Application.Common.Errors;

namespace Lyria.Application.Features.Media;

public static class ImageUploadErrors
{
    public static Error FileRequired() =>
        Error.Validation("Image.FileRequired",
            "Debe adjuntar un archivo de imagen.");

    public static Error TooLarge(long maxBytes) =>
        Error.PayloadTooLarge("Image.TooLarge",
            $"El archivo supera el tamaño máximo permitido de {maxBytes / (1024 * 1024)} MB.");

    public static Error UnsupportedFormat() =>
        Error.UnsupportedMediaType("Image.UnsupportedFormat",
            "Formato no permitido. Solo se aceptan imágenes JPEG, PNG y WebP.");

    public static Error ExtensionMismatch() =>
        Error.UnsupportedMediaType("Image.ExtensionMismatch",
            "La extensión del archivo no coincide con su contenido.");

    public static Error Corrupted() =>
        Error.Validation("Image.Corrupted",
            "El archivo está dañado o incompleto y no se puede procesar como imagen.");

    public static Error DimensionsNotAllowed() =>
        Error.Validation("Image.DimensionsNotAllowed",
            "La imagen supera las dimensiones máximas permitidas.");

    public static Error StorageUnavailable() =>
        Error.Unavailable("Image.StorageUnavailable",
            "El almacenamiento de imágenes no está disponible en este momento.");
}
