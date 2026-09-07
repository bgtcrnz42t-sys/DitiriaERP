using Aegis;
using Aegis.Models;
using Aegis.Models.License;
using Aegis.Utilities;

const string passPhrase = "GearDLM-Aegis-2024!@#$";
string sigFile = Path.Combine(AppContext.BaseDirectory, "signature.bin");

if (args.Length == 1 && args[0] == "--genkey")
{
    Console.WriteLine("Generating new licensing secrets...");
    LicenseUtils.GenerateLicensingSecrets(passPhrase, sigFile);
    Console.WriteLine($"Signature saved to: {sigFile}");
    return 0;
}

if (args.Length == 1 && args[0] == "--extract-pub")
{
    var sig = LicenseUtils.LoadLicensingSecrets(passPhrase, sigFile);
    Console.WriteLine(sig.PublicKey);
    return 0;
}

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  KeyTool <HWID> <Trial|Wholesale|Retail>");
    Console.Error.WriteLine("  KeyTool --genkey");
    return 1;
}

if (!File.Exists(sigFile))
{
    Console.Error.WriteLine($"signature.bin not found at {sigFile}. Run --genkey first.");
    return 1;
}

string hwid = args[0];
string licenseType = args[1];

if (licenseType != "Trial" && licenseType != "Wholesale" && licenseType != "Retail")
{
    Console.Error.WriteLine("License type must be Trial, Wholesale, or Retail.");
    return 1;
}

LicenseUtils.LoadLicensingSecrets(passPhrase, sigFile);

string outputFile = Path.Combine(AppContext.BaseDirectory, $"{licenseType}_{hwid[..Math.Min(8, hwid.Length)]}.bin");

if (licenseType == "Trial")
{
    LicenseGenerator.GenerateNodeLockedLicense(hwid)
        .WithIssuer("GearDLM")
        .WithFeature("LicenseType", Feature.FromString("Trial"))
        .WithExpiryDate(DateTime.UtcNow.AddDays(7))
        .SaveLicense(outputFile);
}
else
{
    LicenseGenerator.GenerateNodeLockedLicense(hwid)
        .WithIssuer("GearDLM")
        .WithFeature("LicenseType", Feature.FromString(licenseType))
        .SaveLicense(outputFile);
}

byte[] fileBytes = File.ReadAllBytes(outputFile);
string b64 = Convert.ToBase64String(fileBytes);

Console.WriteLine(b64);
Console.Error.WriteLine($"License saved: {outputFile}");
return 0;
