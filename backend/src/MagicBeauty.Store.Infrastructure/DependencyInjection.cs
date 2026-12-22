using MagicBeauty.Store.Application.Common.Interfaces;
using MagicBeauty.Store.Application.Features.Sales;
using MagicBeauty.Store.Application.Features.Customers;
using MagicBeauty.Store.Infrastructure.Persistence;
using MagicBeauty.Store.Infrastructure.Persistence.Repositories;
using MagicBeauty.Store.Application.Features.Social;
using MagicBeauty.Store.Infrastructure.Services;
using MagicBeauty.Store.Infrastructure.Social;
using MagicBeauty.Store.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MagicBeauty.Store.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        // Azure SQL serverless se pausa: el primer acceso tarda en reactivarla y la
        // apertura de la conexion se reintenta dentro de un presupuesto acotado.
        services.AddDbContext<MagicBeautyDbContext>(options =>
            options.UseResilientSqlServer(connectionString, DatabaseRetryPolicy.Default));

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ISalesBatchWriter, SalesBatchWriter>();
        services.AddScoped<ICustomerBatchWriter, CustomerBatchWriter>();
        services.AddScoped<ISalesRankingReader, SalesRankingReader>();
        services.AddScoped<IBrandRepository, BrandRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IHomeBannerRepository, HomeBannerRepository>();
        services.AddScoped<IPriceTypeRepository, PriceTypeRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<ITraditionalCatalogRepository, TraditionalCatalogRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ICustomerAdministrationRepository, CustomerAdministrationRepository>();
        services.AddScoped<ICommercialRepurchaseRepository, CommercialRepurchaseRepository>();

        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<ICanvaLinkInspector, CanvaLinkInspector>();
        AddEmailSender(services, configuration, isDevelopment);
        AddFileStorage(services, configuration, isDevelopment);
        AddInstagramFeed(services, configuration);

        return services;
    }

    /// <summary>
    /// Aviso único al iniciar si falta el token de Instagram: la tienda funciona,
    /// pero sin historias ni reels. Nunca escribe el valor del token.
    /// </summary>
    public static void WarnIfInstagramUnconfigured(IServiceProvider services, ILogger logger)
    {
        var options = services.GetRequiredService<IOptions<InstagramOptions>>().Value;

        if (string.IsNullOrWhiteSpace(options.AccessToken))
        {
            logger.LogWarning(
                "Instagram:AccessToken está vacío: /api/social/instagram responderá sin historias ni reels. " +
                "Configúralo en el App Service (Instagram__AccessToken) o con user-secrets en local.");
        }
        else if (string.IsNullOrWhiteSpace(options.UserId))
        {
            logger.LogWarning("Instagram:UserId está vacío: /api/social/instagram responderá sin historias ni reels.");
        }
    }

    /// <summary>
    /// Historias y reels de Instagram (Graph API de Meta). El token viaja en el
    /// encabezado Authorization, nunca en la URL, para que no aparezca en registros.
    /// </summary>
    private static void AddInstagramFeed(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<InstagramOptions>(configuration.GetSection(InstagramOptions.SectionName));
        services.AddMemoryCache();

        services.AddHttpClient<IInstagramFeedService, InstagramFeedService>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<InstagramOptions>>().Value;
            var baseUrl = options.GraphBaseUrl.TrimEnd('/') + "/" + options.GraphVersion.Trim('/') + "/";

            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 2, 30));

            if (options.IsConfigured)
            {
                client.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.AccessToken.Trim());
            }
        });
    }

    /// <summary>
    /// Azure Blob Storage si esta configurado; si no, en Development disco local
    /// (fuera del repositorio) y en otros ambientes un error explicito al subir.
    /// </summary>
    private static void AddFileStorage(
        IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        var azure = configuration.GetSection(AzureBlobStorageOptions.SectionName).Get<AzureBlobStorageOptions>()
            ?? new AzureBlobStorageOptions();

        services.AddSingleton<IFileStorageFactory>(provider => new FileStorageFactory(
            provider.GetRequiredService<IFileStorage>(), azure,
            provider.GetService<LocalFileStorageOptions>(), provider.GetRequiredService<ILogger<AzureBlobFileStorage>>()));

        if (azure.IsConfigured)
        {
            services.AddSingleton(azure);
            services.AddSingleton<IFileStorage, AzureBlobFileStorage>();
        }
        else if (isDevelopment)
        {
            var local = configuration.GetSection(LocalFileStorageOptions.SectionName).Get<LocalFileStorageOptions>()
                ?? new LocalFileStorageOptions();

            // La capa web la usa para servir la carpeta en RequestPath.
            services.AddSingleton(local);
            services.AddSingleton<IFileStorage, LocalFileStorage>();
        }
        else
        {
            services.AddSingleton<IFileStorage, UnconfiguredFileStorage>();
        }
    }

    /// <summary>
    /// SMTP si esta configurado; si no, en Development el correo se deja en el log y
    /// en una carpeta local, y en otros ambientes el envio falla de forma explicita.
    /// </summary>
    private static void AddEmailSender(
        IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        var smtp = configuration.GetSection(SmtpEmailOptions.SectionName).Get<SmtpEmailOptions>()
            ?? new SmtpEmailOptions();

        if (smtp.IsConfigured)
        {
            services.AddSingleton(smtp);
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        else if (isDevelopment)
        {
            var outputDirectory = configuration["Email:DevelopmentOutputDirectory"]
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MagicBeauty",
                    "dev-mail");

            services.AddSingleton<IEmailSender>(provider => new DevelopmentEmailSender(
                provider.GetRequiredService<ILogger<DevelopmentEmailSender>>(),
                outputDirectory));
        }
        else
        {
            services.AddSingleton<IEmailSender, UnconfiguredEmailSender>();
        }
    }
}
