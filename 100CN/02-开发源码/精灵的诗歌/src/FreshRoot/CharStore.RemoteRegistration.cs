using System;
namespace FreshRoot;
public sealed partial class CharStore
{
    internal (bool Ok,string Message) RegisterRemoteAccount(string account,string password)
    {
        if(!AccountCredentials.Valid(account,password)||account.Length<3||password.Length<6)
            return(false,"账号需3—30位小写字母、数字或 _.-，密码需6—64位。");
        lock(_gate)
        {
            if(GetAccount(account).Exists)return(false,"账号已存在，请直接登录。");
            // Registration may create exactly one new account. The legacy
            // CreateAccount update behavior must never replace a password.
            var next=_file.StageRoster();
            next.Accounts=[.._file.Accounts,new AccountRow(account,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),HashPassword(password))];
            try{SaveFile(next);return(true,"注册成功，请登录游戏。");}
            catch(System.Data.Common.DbException){return(false,"数据库暂不可用，注册未完成，请稍后重试。");}
            catch(InvalidOperationException){return(false,"账号记录已变化，注册未完成，请稍后重试。");}
        }
    }
}
