/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Contracts.Services;

public interface IActivationService
{
    Task ActivateAsync(object activationArgs);
}