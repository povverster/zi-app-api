using System.ComponentModel.DataAnnotations;
using System.Text;

using ZiApp.Application.Accounts;
using ZiApp.Domain.Accounts;

namespace ZiApp.Api.Accounts;

/// <summary>
/// One-shot command for an operator with server access. It creates an account and exits
/// without starting a listener. The password never travels in the arguments.
/// </summary>
public static class CreateUserCommand
{
    public const string Name = "create-user";

    private const string Usage =
        "Use: create-user <email> <display name> [--admin] [--language English|Ukrainian|Russian]";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        IServiceProvider services,
        Func<string?> readPassword,
        TextWriter output,
        TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(readPassword);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!TryParse(args, out string email, out string displayName, out AccountRole role, out SupportedLanguage language))
        {
            await error.WriteLineAsync(Usage);
            return 2;
        }

        if (!new EmailAddressAttribute().IsValid(email))
        {
            await error.WriteLineAsync($"'{email}' is not an email address. Nothing changed.");
            return 2;
        }

        try
        {
            string password = readPassword() ?? string.Empty;
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            var provisioningService = scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>();
            AccountProvisioningResult result = await provisioningService.ProvisionAsync(
                new ProvisionAccountCommand(email, displayName, password, role, language));

            if (result.Account is null)
            {
                await error.WriteLineAsync($"Nothing changed. {string.Join(" ", result.Errors)}");
                return 1;
            }

            // People know the SuperAdmin role as Administrator.
            string roleName = result.Account.Role == AccountRole.SuperAdmin ? "Administrator" : "User";
            await output.WriteLineAsync(
                $"Created {result.Account.Email} ({roleName}, {result.Account.PreferredLanguage}). They can sign in now.");
            return 0;
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync($"The user was not created. {exception.GetBaseException().Message}");
            return 1;
        }
    }

    /// <summary>Asks twice without showing the password, or reads one line from redirected input.</summary>
    public static string? ReadPassword()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        Console.Error.WriteLine("At least 12 characters with upper and lower case letters, a digit and a symbol.");
        string password = ReadHidden("Password: ");
        if (password != ReadHidden("Repeat password: "))
        {
            throw new InvalidOperationException("The passwords do not match.");
        }

        return password;
    }

    private static string ReadHidden(string prompt)
    {
        Console.Error.Write(prompt);
        var value = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return value.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                value.Length = Math.Max(0, value.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                value.Append(key.KeyChar);
            }
        }
    }

    private static bool TryParse(
        IReadOnlyList<string> args,
        out string email,
        out string displayName,
        out AccountRole role,
        out SupportedLanguage language)
    {
        List<string> values = [];
        role = AccountRole.User;
        language = SupportedLanguage.English;
        email = displayName = string.Empty;

        for (int index = 0; index < args.Count; index++)
        {
            if (args[index] == "--admin")
            {
                role = AccountRole.SuperAdmin;
            }
            else if (args[index] == "--language" && index + 1 < args.Count)
            {
                string name = args[++index];
                if (!Enum.GetNames<SupportedLanguage>().Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }

                language = Enum.Parse<SupportedLanguage>(name, ignoreCase: true);
            }
            else if (args[index].StartsWith('-'))
            {
                return false;
            }
            else
            {
                values.Add(args[index].Trim());
            }
        }

        if (values.Count != 2)
        {
            return false;
        }

        (email, displayName) = (values[0], values[1]);
        return true;
    }
}