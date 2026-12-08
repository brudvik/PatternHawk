using Mediator;
using Microsoft.Extensions.DependencyInjection;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Services;

[assembly: MediatorOptions(ServiceLifetime = ServiceLifetime.Singleton)]

namespace PatternHawk.Application;

public static class DependencyInjection
{
    /// <summary>Registers the mediator, handlers and application services. Ports are registered by the host.</summary>
    public static IServiceCollection AddPatternHawkApplication(this IServiceCollection services)
    {
        services.AddMediator();
        services.AddSingleton<DecoderRegistry>();
        services.AddSingleton<ModuleService>();
        services.AddSingleton<Features.RadioState>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }
}
