/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Models.GameAnnouncement;

namespace PaiMengLauncher.Services.GameAnnouncement
{
    public interface IGameAnnouncementService
    {
        Task<AnnouncementWrapper?> GetAnnouncementsAsync(
            string languageCode,
            AnnouncementRegion region,
            bool forceRefresh,
            CancellationToken token = default);
    }
}