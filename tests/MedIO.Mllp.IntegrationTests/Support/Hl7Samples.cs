namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>Synthetic HL7 messages. No real patient data or partner names, ever.</summary>
internal static class Hl7Samples
{
    private const string Enc = @"^~\&";

    public static string Message(
        string type = "ORU^R01^ORU_R01",
        string controlId = "CTRL-1",
        string app = "LABAPP",
        string facility = "LABFAC",
        string patientId = "PAT-0001",
        string charset = "",
        string? extraSegment = null,
        string accept = "",
        string application = "") =>
        $"MSH|{Enc}|{app}|{facility}|MEDIO|HOSP|20260101120000||{type}|{controlId}|P|2.5.1|||{accept}|{application}||{charset}\r"
        + $"PID|1||{patientId}^^^HOSP^MR||TESTPATIENT^SYNTHETIC\r"
        + (extraSegment is null ? string.Empty : extraSegment + "\r");
}
