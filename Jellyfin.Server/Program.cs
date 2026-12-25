using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CommandLine;
using Emby.Server.Implementations;
using Emby.Server.Implementations.Configuration;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Extensions;
using Jellyfin.Server.Helpers;
using Jellyfin.Server.Implementations.Extensions;
using Jellyfin.Server.Implementations.StorageHelpers;
using Jellyfin.Server.Implementations.SystemBackupService;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.PreStartupRoutines;
using Jellyfin.Server.Migrations.Stages;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Extensions.Logging;
using static MediaBrowser.Controller.Extensions.ConfigurationExtensions;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace Jellyfin.Server
{
    /// <summary>
    /// Class containing the entry point of the application.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// The name of logging configuration file containing application defaults.
        /// </summary>
        public const string LoggingConfigFileDefault = "logging.default.json";

        /// <summary>
        /// The name of the logging configuration file containing the system-specific override settings.
        /// </summary>
        public const string LoggingConfigFileSystem = "logging.json";

        private static readonly SerilogLoggerFactory _loggerFactory = new SerilogLoggerFactory();
        private static SetupServer? _setupServer;
        private static CoreAppHost? _appHost;
        private static IHost? _jellyfinHost = null;
        private static long _startTimestamp;
        private static ILogger _logger = NullLogger.Instance;
        private static bool _restartOnShutdown;
        private static IStartupLogger<JellyfinMigrationService>? _migrationLogger;
        private static bool _optimizeDatabaseAfterMigration;
        private static string? _restoreFromBackup;

        /// <summary>
        /// The entry point of the application.
        /// </summary>
        /// <param name="args">The command line arguments passed.</param>
        /// <returns><see cref="Task" />.</returns>
        public static Task Main(string[] args)
        {
            static Task ErrorParsingArguments(IEnumerable<Error> errors)
            {
                Environment.ExitCode = 1;
                return Task.CompletedTask;
            }

            // Parse the command line arguments and either start the app or exit indicating error
            return Parser.Default.ParseArguments<StartupOptions>(args)
                .MapResult(StartApp, ErrorParsingArguments);
        }

        private static async Task StartApp(StartupOptions options)
        {
            _restoreFromBackup = options.RestoreArchive;
            _startTimestamp = Stopwatch.GetTimestamp();
            ServerApplicationPaths appPaths = StartupHelpers.CreateApplicationPaths(options);
            appPaths.MakeSanityCheckOrThrow();

            // $JELLYFIN_LOG_DIR needs to be set for the logger configuration manager
            Environment.SetEnvironmentVariable("JELLYFIN_LOG_DIR", appPaths.LogDirectoryPath);

            // Enable cl-va P010 interop for tonemapping on Intel VAAPI
            Environment.SetEnvironmentVariable("NEOReadDebugKeys", "1");
            Environment.SetEnvironmentVariable("EnableExtendedVaFormats", "1");

            await StartupHelpers.InitLoggingConfigFile(appPaths).ConfigureAwait(false);

            // Create an instance of the application configuration to use for application startup
            IConfiguration startupConfig = CreateAppConfiguration(options, appPaths);
            StartupHelpers.InitializeLoggingFramework(startupConfig, appPaths);
            _setupServer = new SetupServer(static () => _jellyfinHost?.Services?.GetService<INetworkManager>(), appPaths, static () => _appHost, _loggerFactory, startupConfig);
            await _setupServer.RunAsync().ConfigureAwait(false);
            _logger = _loggerFactory.CreateLogger("Main");
            StartupLogger.Logger = new StartupLogger(_logger);

            // Use the logging framework for uncaught exceptions instead of std error
            AppDomain.CurrentDomain.UnhandledException += (_, e)
                => _logger.LogCritical((Exception)e.ExceptionObject, "Unhandled Exception");

            _logger.LogInformation(
                "Jellyfin version: {Version}",
                Assembly.GetEntryAssembly()!.GetName().Version!.ToString(3));

            StartupHelpers.LogEnvironmentInfo(_logger, appPaths);

            // If hosting the web client, validate the client content path
            if (startupConfig.HostWebClient())
            {
                var webContentPath = appPaths.WebPath;
                if (!Directory.Exists(webContentPath) || !Directory.EnumerateFiles(webContentPath).Any())
                {
                    _logger.LogError(
                        "The server is expected to host the web client, but the provided content directory is either " +
                        "invalid or empty: {WebContentPath}. If you do not want to host the web client with the " +
                        "server, you may set the '--nowebclient' command line flag, or set" +
                        "'{ConfigKey}=false' in your config settings",
                        webContentPath,
                        HostWebClientKey);
                    Environment.ExitCode = 1;
                    return;
                }
            }

            SetupServer.ReportActivity(StartupActivity.CheckingStorage);
            StorageHelper.TestCommonPathsForStorageCapacity(appPaths, StartupLogger.Logger.With(_loggerFactory.CreateLogger<Startup>()).BeginGroup($"Storage Check"));

            StartupHelpers.PerformStaticInitialization();

            SetupServer.ReportActivity(StartupActivity.Initializing);
            await ApplyStartupMigrationAsync(appPaths, startupConfig, options).ConfigureAwait(false);

            do
            {
                await StartServer(appPaths, options, startupConfig).ConfigureAwait(false);

                if (_restartOnShutdown)
                {
                    _startTimestamp = Stopwatch.GetTimestamp();
                    try
                    {
                        await _setupServer.StopAsync().ConfigureAwait(false);
                        await _setupServer.RunAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // The startup page is optional, losing it must not take the restart down with it.
                        _logger.LogError(ex, "Failed to bring the startup server back up");
                    }
                }
            } while (_restartOnShutdown);

            _setupServer.Dispose();
        }

        private static async Task StartServer(IServerApplicationPaths appPaths, StartupOptions options, IConfiguration startupConfig)
        {
            using CoreAppHost appHost = new CoreAppHost(
                            appPaths,
                            _loggerFactory,
                            options,
                            startupConfig);
            var configurationCompleted = false;
            try
            {
                _jellyfinHost = Host.CreateDefaultBuilder()
                    .UseConsoleLifetime()
                    .ConfigureServices(services => appHost.Init(services))
                    .ConfigureWebHostDefaults(webHostBuilder =>
                    {
                        webHostBuilder.ConfigureWebHostBuilder(appHost, startupConfig, appPaths, _logger);
                        if (bool.TryParse(Environment.GetEnvironmentVariable("JELLYFIN_ENABLE_IIS"), out var iisEnabled) && iisEnabled)
                        {
                            _logger.LogCritical("UNSUPPORTED HOSTING ENVIRONMENT Microsoft Internet Information Services. The option to run Jellyfin on IIS is an unsupported and untested feature. Only use at your own discretion.");
                            webHostBuilder.UseIIS();
                        }
                    })
                    .ConfigureAppConfiguration(config => config.ConfigureAppConfiguration(options, appPaths, startupConfig))
                    .UseSerilog()
                    .ConfigureServices(e => e.RegisterStartupLogger())
                    .Build();

                /*
                 * Initialize the transcode path marker so we avoid starting Jellyfin in a broken state.
                 * This should really be a part of IApplicationPaths but this path is configured differently.
                 */
                EncodingConfigurationExtensions.GetTranscodePath(
                    _jellyfinHost.Services.GetRequiredService<IOptions<EncodingOptions>>().Value,
                    appPaths);

                // Re-use the host service provider in the app host since ASP.NET doesn't allow a custom service collection.
                appHost.ServiceProvider = _jellyfinHost.Services;
                PrepareDatabaseProvider(appHost.ServiceProvider);

                if (!string.IsNullOrWhiteSpace(_restoreFromBackup))
                {
                    SetupServer.ReportActivity(StartupActivity.RestoringBackup);
                    await appHost.ServiceProvider.GetService<IBackupService>()!.RestoreBackupAsync(_restoreFromBackup).ConfigureAwait(false);
                    _restoreFromBackup = null;
                    _restartOnShutdown = true;
                    return;
                }

                var jellyfinMigrationService = ActivatorUtilities.CreateInstance<JellyfinMigrationService>(appHost.ServiceProvider);
                SetupServer.ReportActivity(StartupActivity.PreparingMigrations);
                await jellyfinMigrationService.PrepareSystemForMigration(_logger).ConfigureAwait(false);
                // "Preparing migrations" carries through the DB read; per-migration progress is reported
                // as "Running migration X of Y" from inside the step once the pending set is known.
                _optimizeDatabaseAfterMigration |= await jellyfinMigrationService.MigrateStepAsync(JellyfinMigrationStageTypes.CoreInitialisation, appHost.ServiceProvider).ConfigureAwait(false);

                SetupServer.ReportActivity(StartupActivity.InitializingServices);
                await appHost.InitializeServices(startupConfig).ConfigureAwait(false);
                _appHost = appHost;

                _optimizeDatabaseAfterMigration |= await jellyfinMigrationService.MigrateStepAsync(JellyfinMigrationStageTypes.AppInitialisation, appHost.ServiceProvider).ConfigureAwait(false);
                await jellyfinMigrationService.CleanupSystemAfterMigration(_logger).ConfigureAwait(false);
                await OptimizeDatabaseAfterMigrationAsync(appHost.ServiceProvider).ConfigureAwait(false);
                try
                {
                    configurationCompleted = true;
                    await _setupServer!.StopAsync().ConfigureAwait(false);

                    if (options.StartupMode is null or Configuration.StartupMode.MediaServer)
                    {
                        await _jellyfinHost.StartAsync().ConfigureAwait(false);

                        if (!OperatingSystem.IsWindows() && startupConfig.UseUnixSocket())
                        {
                            var socketPath = StartupHelpers.GetUnixSocketPath(startupConfig, appPaths);

                            StartupHelpers.SetUnixSocketPermissions(startupConfig, socketPath, _logger);
                        }
                    }
                }
                catch (Exception)
                {
                    _logger.LogError("Kestrel failed to start! This is most likely due to an invalid address or port bind - correct your bind configuration in network.xml and try again");
                    throw;
                }

                if (options.StartupMode is null or Configuration.StartupMode.MediaServer)
                {
                    await appHost.RunStartupTasksAsync().ConfigureAwait(false);
                    _logger.LogInformation("Startup complete {Time:g}", Stopwatch.GetElapsedTime(_startTimestamp));

                    try
                    {
                        await _jellyfinHost.WaitForShutdownAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // A hosted service that throws or times out while stopping must not cancel a pending restart.
                        _logger.LogError(ex, "Failure while stopping the server");
                    }
                }

                _restartOnShutdown = appHost.ShouldRestart;
                _restoreFromBackup = appHost.RestoreBackupPath;
            }
            catch (Exception ex)
            {
                _restartOnShutdown = false;
                _logger.LogCritical(ex, "Error while starting server");
                if (options.StartupMode is not (null or Configuration.StartupMode.MediaServer))
                {
                    // A MigrateSystem or SeedSystem run is started from a script, which can only tell that it failed by the exit code.
                    Environment.ExitCode = 1;
                }

                if (_setupServer!.IsAlive && !configurationCompleted)
                {
                    _setupServer!.SoftStop();
                    if (options.StartupMode is null or Configuration.StartupMode.MediaServer)
                    {
                        await Task.Delay(TimeSpan.FromMinutes(10)).ConfigureAwait(false);
                    }

                    await _setupServer!.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                // Don't throw additional exception if startup failed.
                if (appHost.ServiceProvider is not null)
                {
                    _logger.LogInformation("Preparing the database for shutdown...");

                    var databaseProvider = appHost.ServiceProvider.GetRequiredService<IJellyfinDatabaseProvider>();
                    await databaseProvider.RunShutdownTask(CancellationToken.None).ConfigureAwait(false);
                }

                _appHost = null;
                _jellyfinHost?.Dispose();
                _jellyfinHost = null;
            }
        }

        /// <summary>
        /// [Internal]Runs the startup Migrations.
        /// </summary>
        /// <remarks>
        /// Not intended to be used other then by jellyfin and its tests.
        /// </remarks>
        /// <param name="appPaths">Application Paths.</param>
        /// <param name="startupConfig">Startup Config.</param>
        /// <param name="startupOptions">The applications startup options.</param>
        /// <returns>A task.</returns>
        public static async Task ApplyStartupMigrationAsync(ServerApplicationPaths appPaths, IConfiguration startupConfig, StartupOptions startupOptions)
        {
            _migrationLogger = StartupLogger.Logger.BeginGroup<JellyfinMigrationService>($"Migration Service");

            // The migrations are tracked in the database, so its settings have to be migrated before any of them can run.
            var databaseXmlPath = Path.Combine(appPaths.ConfigurationDirectoryPath, "database.xml");
            if (File.Exists(databaseXmlPath))
            {
                MigrateSettingsXmlToJson.Migrate<DatabaseConfigurationOptions>(
                    databaseXmlPath,
                    Path.Combine(appPaths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.DatabaseJsonFile),
                    JellyfinConfigurationConstants.DatabaseConfigurationKey,
                    _logger);
                ((IConfigurationRoot)startupConfig).Reload();
            }

            var migrationStartupServiceProvider = new ServiceCollection()
                .AddLogging(d => d.AddSerilog())
                .Configure<DatabaseConfigurationOptions>(startupConfig.GetSection(JellyfinConfigurationConstants.DatabaseConfigurationKey))
                .AddSingleton<IWritableOptions<DatabaseConfigurationOptions>>(sp =>
                    new WritableOptions<DatabaseConfigurationOptions>(
                        sp.GetRequiredService<IOptionsMonitor<DatabaseConfigurationOptions>>(),
                        (IConfigurationRoot)startupConfig,
                        JellyfinConfigurationConstants.DatabaseConfigurationKey,
                        Path.Combine(appPaths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.DatabaseJsonFile)))
                .AddJellyfinDbContext(startupConfig, appPaths)
                .AddSingleton<IApplicationPaths>(appPaths)
                .AddSingleton<ServerApplicationPaths>(appPaths)
                .RegisterStartupLogger();

            var startupService = migrationStartupServiceProvider.BuildServiceProvider();

            PrepareDatabaseProvider(startupService);

            var jellyfinMigrationService = ActivatorUtilities.CreateInstance<JellyfinMigrationService>(startupService);
            await jellyfinMigrationService.CheckFirstTimeRunOrMigration(appPaths, startupOptions).ConfigureAwait(false);
            _optimizeDatabaseAfterMigration |= await jellyfinMigrationService.MigrateStepAsync(Migrations.Stages.JellyfinMigrationStageTypes.PreInitialisation, startupService).ConfigureAwait(false);

            // The migrations can write settings files. The file watcher only picks them up after a delay,
            // but the server reads its ports and certificate from this configuration right away.
            ((IConfigurationRoot)startupConfig).Reload();
        }

        /// <summary>
        /// [Internal]Runs the Jellyfin migrator service with the Core stage.
        /// </summary>
        /// <remarks>
        /// Not intended to be used other then by jellyfin and its tests.
        /// </remarks>
        /// <param name="serviceProvider">The service provider.</param>
        /// <param name="jellyfinMigrationStage">The stage to run.</param>
        /// <returns>A task.</returns>
        public static async Task ApplyCoreMigrationsAsync(IServiceProvider serviceProvider, Migrations.Stages.JellyfinMigrationStageTypes jellyfinMigrationStage)
        {
            var jellyfinMigrationService = ActivatorUtilities.CreateInstance<JellyfinMigrationService>(serviceProvider, _migrationLogger!);
            _optimizeDatabaseAfterMigration |= await jellyfinMigrationService.MigrateStepAsync(jellyfinMigrationStage, serviceProvider).ConfigureAwait(false);
        }

        private static async Task OptimizeDatabaseAfterMigrationAsync(IServiceProvider serviceProvider)
        {
            if (!_optimizeDatabaseAfterMigration)
            {
                return;
            }

            // Reset first: a restart runs no migrations and must not optimize again.
            _optimizeDatabaseAfterMigration = false;
            SetupServer.ReportActivity(StartupActivity.OptimizingDatabase);
            _logger.LogInformation("Migrations have been applied, optimizing the database... This might take a while");

            try
            {
                // Deliberately untimed: incomplete statistics are worse than a slow start.
                var databaseProvider = serviceProvider.GetRequiredService<IJellyfinDatabaseProvider>();
                await databaseProvider.RunScheduledOptimisation(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A missed optimization only costs performance, so never fail startup over this.
                _logger.LogError(ex, "Error while optimizing the database after migration");
            }
        }

        /// <summary>
        /// Create the application configuration.
        /// </summary>
        /// <param name="commandLineOpts">The command line options passed to the program.</param>
        /// <param name="appPaths">The application paths.</param>
        /// <returns>The application configuration.</returns>
        public static IConfiguration CreateAppConfiguration(StartupOptions commandLineOpts, IApplicationPaths appPaths)
        {
            return new ConfigurationBuilder()
                .ConfigureAppConfiguration(commandLineOpts, appPaths)
                .Build();
        }

        private static IConfigurationBuilder ConfigureAppConfiguration(
            this IConfigurationBuilder config,
            StartupOptions commandLineOpts,
            IApplicationPaths appPaths,
            IConfiguration? startupConfig = null)
        {
            // Use the swagger API page as the default redirect path if not hosting the web client
            var inMemoryDefaultConfig = ConfigurationOptions.DefaultConfiguration;
            if (startupConfig is not null && !startupConfig.HostWebClient())
            {
                inMemoryDefaultConfig[DefaultRedirectKey] = "api-docs/swagger";
            }

            return config
                .SetBasePath(appPaths.ConfigurationDirectoryPath)
                .AddInMemoryCollection(inMemoryDefaultConfig)
                .AddJsonFile(LoggingConfigFileDefault, optional: false, reloadOnChange: true)
                .AddJsonFile(LoggingConfigFileSystem, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.SystemJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.EncodingJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.NetworkJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.BrandingJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.DatabaseJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.LiveTvJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.XbmcMetadataJsonFile, optional: true, reloadOnChange: true)
                .AddJsonFile(JellyfinConfigurationConstants.MetadataJsonFile, optional: true, reloadOnChange: true)
                .AddEnvironmentVariables("JELLYFIN_")
                .AddInMemoryCollection(commandLineOpts.ConvertToConfig());
        }

        private static void PrepareDatabaseProvider(IServiceProvider services)
        {
            var factory = services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
            var provider = services.GetRequiredService<IJellyfinDatabaseProvider>();
            provider.DbContextFactory = factory;
        }
    }
}
