using System.Text.RegularExpressions;

namespace ResticDesktop.Core.Security;

public interface ISecretRedactor
{
    string Redact(string input);
    string RedactUri(string uriString);
}

public class SecretRedactor : ISecretRedactor
{
    private static readonly Regex PasswordFlagPattern = new(
        @"(--password|--password-file|--repo-password|RESTIC_PASSWORD=|AWS_SECRET_ACCESS_KEY=|AZURE_ACCOUNT_KEY=|AZURE_ACCOUNT_SAS=|B2_ACCOUNT_KEY=|OS_PASSWORD=|password=|secret_key=|access_token=|token=|key=)(\s*[:=]?\s*)([^\s"";&]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SignedQueryParamPattern = new(
        @"([?&](?:X-Amz-Signature|X-Amz-Security-Token|X-Amz-Credential|sig|sas|se|sp|sv|sr|signature|auth|token|access_token|api_key|apikey)=)([^&\s""'<>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AuthTokenPattern = new(
        @"(bearer\s+[a-zA-Z0-9_\-\.]+)|(AWS4-HMAC-SHA256\s+[a-zA-Z0-9_\-\./+=]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UriUserInfoPattern = new(
        @"://([^:@\s/]+):([^@\s/]+)@",
        RegexOptions.Compiled);

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var result = PasswordFlagPattern.Replace(input, "$1$2***REDACTED***");
        result = SignedQueryParamPattern.Replace(result, "$1***REDACTED***");
        result = AuthTokenPattern.Replace(result, "***REDACTED_TOKEN***");
        result = RedactUri(result);

        return result;
    }

    public string RedactUri(string uriString)
    {
        if (string.IsNullOrEmpty(uriString))
            return uriString;

        var result = UriUserInfoPattern.Replace(uriString, "://$1:***REDACTED***@");
        result = SignedQueryParamPattern.Replace(result, "$1***REDACTED***");
        return result;
    }
}
