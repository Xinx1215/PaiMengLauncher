/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services.AuthTicket;

public interface IAuthTicketService
{
    Task<AuthTicketResult> CreateAuthTicketAsync(string accountId);
}