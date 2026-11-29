// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Plugin.Enums;
using Shoko.Abstractions.Plugin.Models;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// The plugin. Its identity comes from the project's <c>Plugin*</c>
/// properties; this half registers its page, settings and services.
/// </summary>
public partial class Plugin : IPlugin<AnimeThemesConfiguration>, IPluginServiceRegistration
{
    private const string UserAgent = "shoko-plugin-animethemes";

    /// <summary>The plugin's page, for admins: settings, Scan library, Stop, Undo all and the report.</summary>
    public IReadOnlyList<PluginPage> GetPages() =>
    [
        new() { Name = "AnimeThemes", Url = "/plugin/animethemes/page", Visibility = PluginPageVisibility.Admin, CanEmbed = true },
    ];

    /// <inheritdoc/>
    public static void RegisterServices(IServiceCollection serviceCollection, IApplicationPaths applicationPaths)
    {
        serviceCollection
            .AddHttpClient(AnimeThemesClient.HttpClientName, client =>
            {
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, Version));
                client.Timeout = TimeSpan.FromSeconds(60);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(2) });

        serviceCollection
            .AddHttpClient(AnimeThemesClient.DownloadClientName, client =>
            {
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, Version));
                client.Timeout = TimeSpan.FromMinutes(10);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) });

        serviceCollection
            .AddHttpClient(MappingStore.HttpClientName, client =>
            {
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, Version));
                client.Timeout = TimeSpan.FromMinutes(5);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });

        serviceCollection.AddSingleton(provider =>
        {
            var paths = provider.GetRequiredService<PluginPaths<Plugin>>();
            return new ThemeLedger(paths.GetDatabaseFile("ledger.json"));
        });

        serviceCollection.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<ConfigurationProvider<AnimeThemesConfiguration>>();
            return new RequestGate(() => config.Load().RequestsPerMinute, TimeProvider.System);
        });

        serviceCollection.AddSingleton<IAnimeThemesSource>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            var config = provider.GetRequiredService<ConfigurationProvider<AnimeThemesConfiguration>>();
            return new AnimeThemesClient(
                () => factory.CreateClient(AnimeThemesClient.HttpClientName),
                () => factory.CreateClient(AnimeThemesClient.DownloadClientName),
                () => config.Load().ApiUrl,
                provider.GetRequiredService<RequestGate>());
        });

        serviceCollection.AddSingleton<IMappingSource>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            var config = provider.GetRequiredService<ConfigurationProvider<AnimeThemesConfiguration>>();
            var paths = provider.GetRequiredService<PluginPaths<Plugin>>();
            return new MappingStore(
                () => factory.CreateClient(MappingStore.HttpClientName),
                () => config.Load(),
                paths.GetCacheFile("anibridge-mappings.json"),
                TimeProvider.System,
                provider.GetRequiredService<ILogger<MappingStore>>());
        });

        serviceCollection.AddSingleton<ILibrary>(provider => new ShokoLibrary(
            provider.GetRequiredService<IMetadataService>(),
            provider.GetRequiredService<IVideoService>(),
            provider.GetRequiredService<ThemeLedger>(),
            provider.GetRequiredService<ILogger<ShokoLibrary>>()));

        serviceCollection.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<ConfigurationProvider<AnimeThemesConfiguration>>();
            return new ThemesService(
                provider.GetRequiredService<ILibrary>(),
                provider.GetRequiredService<IAnimeThemesSource>(),
                provider.GetRequiredService<IMappingSource>(),
                provider.GetRequiredService<ThemeLedger>(),
                () => config.Load(),
                TimeProvider.System,
                provider.GetRequiredService<ILogger<ThemesService>>(),
                store: new ScanStore(provider.GetRequiredService<PluginPaths<Plugin>>().GetDatabaseFile("last-scan.json")));
        });

        serviceCollection.AddSingleton(new DownloadTokens(TimeProvider.System));
    }

    private static string Version => typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
}
