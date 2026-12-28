using System;
using System.Collections.Generic;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;

namespace MediaBrowser.Model.MediaInfo
{
    /// <summary>
    /// Class PlaybackInfoResponse.
    /// </summary>
    public class PlaybackInfoResponse
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PlaybackInfoResponse" /> class.
        /// </summary>
        public PlaybackInfoResponse()
        {
            MediaSources = Array.Empty<MediaSourceInfo>();
        }

        /// <summary>
        /// Gets the stream identifier. This is <see cref="PlaySessionId"/> as a GUID, or <c>null</c> when it is not a GUID.
        /// </summary>
        /// <value>The stream identifier.</value>
        /// <remarks>
        /// This will eventually replace <see cref="PlaySessionId"/> everywhere so the identifier is formatted as a proper GUID in the OpenAPI specification.
        /// </remarks>
        public Guid? Id => Guid.TryParse(PlaySessionId, out var id) ? id : null;

        /// <summary>
        /// Gets or sets the media sources.
        /// </summary>
        /// <value>The media sources.</value>
        public IReadOnlyList<MediaSourceInfo> MediaSources { get; set; }

        /// <summary>
        /// Gets or sets the play session identifier.
        /// </summary>
        /// <value>The play session identifier.</value>
        public string? PlaySessionId { get; set; }

        /// <summary>
        /// Gets or sets the error code.
        /// </summary>
        /// <value>The error code.</value>
        public PlaybackErrorCode? ErrorCode { get; set; }
    }
}
