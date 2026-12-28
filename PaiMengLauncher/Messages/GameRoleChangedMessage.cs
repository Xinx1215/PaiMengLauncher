/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Messages;

public sealed record GameRoleChangedMessage(string AccountId, string Uid, string Region);

public sealed record GameRolesUpdatedMessage(string AccountId);

public sealed record FeatureGameRoleChangedMessage(PaiMengLauncher.Services.GameRoleScope Scope);