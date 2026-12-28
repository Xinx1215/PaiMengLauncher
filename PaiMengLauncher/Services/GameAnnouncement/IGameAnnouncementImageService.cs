/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services.GameAnnouncement
{
    public interface IGameAnnouncementImageService
    {
        Task<byte[]?> GetImageBytesAsync(string? url, CancellationToken token = default);
    }
}