/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Models;

namespace PaiMengLauncher.Contracts.Services;

public interface ICommunityCheckinService
{
    Task<CheckinTypeResult> ExecuteCheckinAsync(AccountCredentials account);
}
