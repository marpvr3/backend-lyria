using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;
using Lyria.Infrastructure.Notifications;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.ReadServices;
using Lyria.Infrastructure.Persistence.Repositories;
using Lyria.Infrastructure.Security;
using Lyria.Infrastructure.Services;
using Lyria.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lyria.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        string connectionString = configuration.GetConnectionString("LyriaDatabase")
            ?? throw new InvalidOperationException(
                "No se configuró 'ConnectionStrings:LyriaDatabase'. " +
                "Defina la variable de entorno ConnectionStrings__LyriaDatabase " +
                "o configúrela en appsettings.Development.json / User Secrets.");

        services.AddSingleton(TimeProvider.System);

        services.AddDbContext<LyriaDbContext>(options =>
            options.UseSqlServer(connectionString, sqlOptions =>
                sqlOptions.MigrationsAssembly(typeof(LyriaDbContext).Assembly.FullName)));

        services.AddScoped<IEstablishmentCategoryRepository, EstablishmentCategoryRepository>();
        services.AddScoped<IEstablishmentCategoryReadService, EstablishmentCategoryReadService>();

        services.AddScoped<IEstablishmentRepository, EstablishmentRepository>();
        services.AddScoped<IEstablishmentReadService, EstablishmentReadService>();

        services.AddScoped<IEstablishmentBranchRepository, EstablishmentBranchRepository>();
        services.AddScoped<IEstablishmentBranchReadService, EstablishmentBranchReadService>();

        services.AddScoped<IRestrictionRepository, RestrictionRepository>();
        services.AddScoped<IRestrictionReadService, RestrictionReadService>();

        services.AddScoped<IServiceRepository, ServiceRepository>();
        services.AddScoped<IServiceReadService, ServiceReadService>();

        services.AddScoped<IEstablishmentBranchServiceRepository, EstablishmentBranchServiceRepository>();
        services.AddScoped<IEstablishmentBranchServiceReadService, EstablishmentBranchServiceReadService>();

        services.AddScoped<IEstablishmentBranchRestrictionRepository, EstablishmentBranchRestrictionRepository>();
        services.AddScoped<IEstablishmentBranchRestrictionReadService, EstablishmentBranchRestrictionReadService>();

        services.AddScoped<IBranchScheduleRepository, BranchScheduleRepository>();
        services.AddScoped<IBranchScheduleReadService, BranchScheduleReadService>();

        services.AddScoped<IBranchImageRepository, BranchImageRepository>();
        services.AddScoped<IBranchImageReadService, BranchImageReadService>();

        services.AddScoped<IBranchSpecialScheduleRepository, BranchSpecialScheduleRepository>();
        services.AddScoped<IBranchSpecialScheduleReadService, BranchSpecialScheduleReadService>();
        services.AddScoped<IBranchAvailabilityReadService, BranchAvailabilityReadService>();

        services.AddScoped<IPublicEstablishmentReadService, PublicEstablishmentReadService>();
        services.AddScoped<IPublicBranchReadService, PublicBranchReadService>();
        services.AddScoped<IPublicBranchMapReadService, PublicBranchMapReadService>();
        services.AddScoped<IPublicCatalogReadService, PublicCatalogReadService>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserReadService, UserReadService>();

        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IRoleReadService, RoleReadService>();

        services.AddScoped<IUserRoleRepository, UserRoleRepository>();
        services.AddScoped<IUserRoleReadService, UserRoleReadService>();

        services.AddScoped<IUserRestrictionRepository, UserRestrictionRepository>();
        services.AddScoped<IUserRestrictionReadService, UserRestrictionReadService>();

        services.AddScoped<IAuthorizationReadService, AuthorizationReadService>();

        services.AddScoped<IMobileRegistrationWriter, MobileRegistrationWriter>();

        // Coordinación de las operaciones administrativas: bloqueo de aplicación común, escritor
        // transaccional y escritor de eventos de seguridad. Ninguna está conectada a un endpoint.
        services.AddSingleton(AdministrativeCoordinationOptions.FromValue(
            configuration[AdministrativeCoordinationOptions.TimeoutKey]));
        services.AddSingleton<IAdministrativeLock, SqlServerAdministrativeLock>();
        services.AddScoped<ISecurityEventRecorder, SecurityEventRecorder>();

        // Eventos de operaciones exitosas que se guardan en la misma transacción del caso de uso (cargas de imagen).
        services.AddScoped<ISecurityEventStager, SecurityEventStager>();
        services.AddScoped<UserSessionInvalidator>();
        services.AddScoped<AdministrativeOperationRunner>();
        services.AddScoped<IAdministrativeWriter, AdministrativeWriter>();

        services.AddScoped<IUserRefreshTokenRepository, UserRefreshTokenRepository>();
        services.AddScoped<IAuthenticationSessionWriter, AuthenticationSessionWriter>();
        services.AddScoped<IPasswordChangeWriter, PasswordChangeWriter>();

        services.AddScoped<IUserEmailVerificationRepository, UserEmailVerificationRepository>();
        services.AddScoped<IEmailVerificationWriter, EmailVerificationWriter>();

        services.AddScoped<IEmailChangeRequestRepository, EmailChangeRequestRepository>();
        services.AddScoped<IEmailChangeWriter, EmailChangeWriter>();

        services.AddScoped<IPasswordResetRequestRepository, PasswordResetRequestRepository>();
        services.AddScoped<IPasswordResetWriter, PasswordResetWriter>();

        // Carga de imágenes: almacenamiento local, analizador de contenido y límites vigentes.
        // ImageStorageOptions se enlaza en el composition root de Api, junto al resto de las opciones.
        services.AddScoped<IImageStorage, LocalImageStorage>();
        services.AddSingleton<IImageInspector, ImageInspector>();
        services.AddSingleton<IImageUploadPolicy, ImageUploadPolicy>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();

        // JwtOptions y EmailVerificationOptions se enlazan y validan en el composition
        // root de Api, junto al resto de las opciones de la aplicación.
        services.AddSingleton<IAccessTokenService, JwtAccessTokenService>();
        services.AddSingleton<IRefreshTokenGenerator, RefreshTokenGenerator>();

        services.AddSingleton<IEmailVerificationCodeGenerator, EmailVerificationCodeGenerator>();
        services.AddSingleton<IEmailVerificationCodeHasher, EmailVerificationCodeHasher>();

        // El proveedor de correo es el único componente que conoce SMTP. Se registra como
        // Scoped para que un ambiente de pruebas pueda sustituirlo sin afectar al resto.
        services.AddScoped<IEmailSender, SmtpEmailSender>();

        services.AddSingleton<ITimeZoneService, TimeZoneService>();
        services.AddSingleton<IBranchTimeZoneDefaults, BranchTimeZoneDefaults>();
        services.AddSingleton<IMobileRegistrationDefaults, MobileRegistrationDefaults>();
        services.AddSingleton<IEmailVerificationDefaults, EmailVerificationDefaults>();
        services.AddSingleton<IEmailChangeDefaults, EmailChangeDefaults>();
        services.AddSingleton<IPasswordResetDefaults, PasswordResetDefaults>();

        return services;
    }
}
