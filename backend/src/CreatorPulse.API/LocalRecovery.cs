using CreatorPulse.Infrastructure;
using Microsoft.AspNetCore.Identity;

namespace CreatorPulse.API;

// Local console only. The operator must independently verify the creator and workspace GUID.
internal static class LocalRecovery
{
    public static async Task Run(UserManager<CreatorPulseUser> users, string id)
    {
        if (Console.IsInputRedirected || !Guid.TryParse(id, out var key) || key == EfSocialDataRepository.DemoUserId)
            throw new InvalidOperationException("Recovery requires an interactive console and a personal user GUID.");
        var user = await users.FindByIdAsync(key.ToString()) ?? throw new InvalidOperationException("Unknown workspace.");
        if (await users.HasPasswordAsync(user) || !(await users.GetLoginsAsync(user)).Any(x=>x.LoginProvider == "Google"))
            throw new InvalidOperationException("Only external Google accounts without passwords are eligible.");
        Console.WriteLine("After independently verifying ownership, type the workspace GUID to confirm.");
        if (!Guid.TryParse(Console.ReadLine(),out var match) || match != key) return;
        var password = Read("New password");
        if (password != Read("Confirm password")) throw new InvalidOperationException("Passwords differ.");
        var result = await users.AddPasswordAsync(user,password);
        if (!result.Succeeded) throw new InvalidOperationException("Password enrollment failed. Check the Identity requirements.");
        Console.WriteLine("Native password enrolled for the existing workspace.");
    }

    private static string Read(string prompt)
    {
        Console.WriteLine(prompt);
        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Enter) return new string(chars.ToArray());
            if (key.Key == ConsoleKey.Backspace && chars.Count>0) chars.RemoveAt(chars.Count-1);
            else if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
        }
    }
}
