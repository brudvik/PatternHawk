using Microsoft.Extensions.DependencyInjection;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Export;
using PatternHawk.Infrastructure.Export;
using PatternHawk.Infrastructure.Files;
using PatternHawk.Infrastructure.Library;
using PatternHawk.Infrastructure.Online;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPatternHawkInfrastructure(this IServiceCollection services, AppPaths? paths = null)
    {
        services.AddSingleton(paths ?? new AppPaths());
        services.AddSingleton<IModuleRepository>(sp => SqliteModuleRepository.OpenFile(sp.GetRequiredService<AppPaths>().LibraryDatabase));
        services.AddSingleton<IModuleFileReader, ModuleFileReader>();
        services.AddSingleton<IFolderWatcher, FolderWatcher>();
        services.AddSingleton<IMp3Encoder, LameMp3Encoder>();
        services.AddSingleton<IVideoEncoder, PatternHawk.Infrastructure.Video.SystemVideoEncoder>();
        services.AddSingleton<IRichPresence, PatternHawk.Infrastructure.Online.DiscordPresence>();
        services.AddSingleton(_ => new OnlineHttp());
        services.AddSingleton<ModlandCatalog>();
        services.AddSingleton<IOnlineCatalog>(sp => sp.GetRequiredService<ModlandCatalog>());
        services.AddSingleton<IOnlineRadio>(sp => sp.GetRequiredService<ModlandCatalog>());
        services.AddSingleton<IOnlineCatalog, ModArchiveCatalog>();
        services.AddSingleton<IModuleDownloader, ModuleDownloader>();
        services.AddSingleton<IHvscDocuments, HvscDocuments>();
        services.AddSingleton<IPlaylistStore, JsonPlaylistStore>();
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        return services;
    }
}
