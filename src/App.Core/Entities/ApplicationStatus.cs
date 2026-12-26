namespace App.Core.Entities;

public enum ApplicationStatus
{
    Pending,
    Reviewed,
    Shortlisted,
    Accepted,
    Rejected,

    /// <summary>
    /// Set by the system, never by a recruiter: the job was deleted while the application was still open.
    /// </summary>
    Cancelled
}
