namespace Aiflow.Tools;

/// <summary>Where a session is open: nowhere, only in consoles of the aiflow panel, or in an external terminal.</summary>
public enum Attachment
{
    None,
    Panel,
    External,
}
