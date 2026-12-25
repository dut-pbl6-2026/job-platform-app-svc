using SharedKernel;

namespace App.Core.Entities;

/// <summary>
/// Records that a stage template already created its tasks for an application, so entering the stage
/// again (even after those tasks were deleted) creates nothing (SRS TASK-03).
/// </summary>
public class StageTaskRun : Entity
{
    public Guid ApplicationId { get; private set; }
    public Guid TemplateId { get; private set; }

    private StageTaskRun() { }

    public StageTaskRun(Guid applicationId, Guid templateId)
    {
        ApplicationId = applicationId;
        TemplateId = templateId;
    }
}
