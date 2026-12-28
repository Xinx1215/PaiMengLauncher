/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Contracts.Services
{
    public interface IUidLookupService
    {
        Task<IReadOnlyList<string>> LoadAndWriteUidsAsync();
    }
}