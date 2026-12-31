#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Queues the download of subtitles for the movies and episodes that miss some.
    /// </summary>
    public class SubtitleScheduledTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IPostProcessingQueue _queue;
        private readonly ILocalizationManager _localization;
        private readonly ISubtitleProvider[] _subtitleProviders;

        public SubtitleScheduledTask(
            ILibraryManager libraryManager,
            IPostProcessingQueue queue,
            ILocalizationManager localization,
            IEnumerable<ISubtitleProvider> subtitleProviders)
        {
            _libraryManager = libraryManager;
            _queue = queue;
            _localization = localization;
            _subtitleProviders = subtitleProviders.ToArray();
        }

        public string Name => _localization.GetLocalizedString("TaskDownloadMissingSubtitles");

        public string Description => _localization.GetLocalizedString("TaskDownloadMissingSubtitlesDescription");

        public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

        public string Key => "DownloadSubtitles";

        public bool IsHidden => false;

        public bool IsEnabled => true;

        public bool IsLogged => true;

        /// <inheritdoc />
        public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        {
            var types = new[] { BaseItemKind.Episode, BaseItemKind.Movie };

            var videoIds = new HashSet<Guid>();

            foreach (var library in _libraryManager.RootFolder.Children.ToList())
            {
                var libraryOptions = _libraryManager.GetLibraryOptions(library);

                string[] subtitleDownloadLanguages;
                bool skipIfEmbeddedSubtitlesPresent;
                bool skipIfAudioTrackMatches;

                if (libraryOptions.SubtitleDownloadLanguages is null)
                {
                    // Skip this library if subtitle download languages are not configured
                    continue;
                }

                if (_subtitleProviders.All(provider => libraryOptions.DisabledSubtitleFetchers.Contains(provider.Name, StringComparer.OrdinalIgnoreCase)))
                {
                    // Skip this library if all subtitle providers are disabled
                    continue;
                }

                subtitleDownloadLanguages = libraryOptions.SubtitleDownloadLanguages;
                skipIfEmbeddedSubtitlesPresent = libraryOptions.SkipSubtitlesIfEmbeddedSubtitlesPresent;
                skipIfAudioTrackMatches = libraryOptions.SkipSubtitlesIfAudioTrackMatches;

                foreach (var lang in subtitleDownloadLanguages)
                {
                    var query = new InternalItemsQuery
                    {
                        MediaTypes = new[] { MediaType.Video },
                        IsVirtualItem = false,
                        IncludeItemTypes = types,
                        DtoOptions = new DtoOptions(false),
                        SourceTypes = new[] { SourceType.Library },
                        Parent = library,
                        Recursive = true,
                        IncludeOwnedItems = true
                    };

                    if (skipIfAudioTrackMatches)
                    {
                        query.HasNoAudioTrackWithLanguage = lang;
                    }

                    if (skipIfEmbeddedSubtitlesPresent)
                    {
                        // Exclude if it already has any subtitles of the same language
                        query.HasNoSubtitleTrackWithLanguage = lang;
                    }
                    else
                    {
                        // Exclude if it already has external subtitles of the same language
                        query.HasNoExternalSubtitleTrackWithLanguage = lang;
                    }

                    videoIds.UnionWith(_libraryManager.GetItemList(query).Select(v => v.Id));
                }
            }

            return _queue.BackfillAsync(PostProcessingJobTypes.Subtitles, videoIds, progress, 0, cancellationToken);
        }

        /// <inheritdoc />
        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return new[]
            {
                // Every so often
                new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(24).Ticks }
            };
        }
    }
}
