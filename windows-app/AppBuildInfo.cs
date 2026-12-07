using System.Reflection;

namespace NexaRemote.App;

internal static class AppBuildInfo
{
    public static int BuildNumber
    {
        get
        {
            var value = Assembly.GetExecutingAssembly()
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "NexaBuildNumber")
                ?.Value;
            if (!int.TryParse(value, out var buildNumber) || buildNumber < 1)
            {
                throw new InvalidOperationException("The application build number is missing or invalid.");
            }

            return buildNumber;
        }
    }
}
