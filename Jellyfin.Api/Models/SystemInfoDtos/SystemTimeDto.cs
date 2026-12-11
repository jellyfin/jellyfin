using System;

namespace Jellyfin.Api.Models.SystemInfoDtos;

/// <summary>
/// Contains information about the system time.
/// </summary>
public record SystemTimeDto
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SystemTimeDto"/> class.
    /// </summary>
    /// <param name="receiveTime">The UTC time this request was received.</param>
    /// <param name="respondTime">The UTC time a response has been sent.</param>
    public SystemTimeDto(DateTime receiveTime, DateTime respondTime)
    {
        ReceiveTime = receiveTime;
        RespondTime = respondTime;
    }

    /// <summary>
    /// Gets or sets the receival time.
    /// </summary>
    public DateTime ReceiveTime { get; set; }

    /// <summary>
    /// Gets or sets the response time.
    /// </summary>
    public DateTime RespondTime { get; set; }
}
