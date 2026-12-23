#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

internal static class AccountCredentials
{
    internal static bool Valid(string? account, string? password) =>
        account is { Length: >= 1 and <= 30 } && password is { Length: >= 1 and <= 64 } &&
        account.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-');

    internal static bool Verify(CharStore store, string? account, string? password)
    {
        if (!Valid(account, password)) return false;
        var credential = store.GetAccount(account!);
        return credential.Exists && CharStore.CheckPassword(password!, credential.PasswordHash);
    }
}
