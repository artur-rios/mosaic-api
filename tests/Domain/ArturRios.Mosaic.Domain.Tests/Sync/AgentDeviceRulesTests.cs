using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Sync;

public class AgentDeviceRulesTests
{
    private const long ProjectKey = 11;
    private const long OtherKey = 12;

    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<long> s_projects = new HashSet<long> { ProjectKey };

    private static Item Stored(long contentKeyId, DateTimeOffset? trashedAt = null) =>
        new() { ContentKeyId = contentKeyId, CurrentRevision = 4, TrashedAt = trashedAt };

    [UnitFact]
    public void GivenAFullDevice_WhenItUploadsAnything_ThenNothingIsRefused()
    {
        // Act
        var refusal = AgentDeviceRules.CheckUpload(DeviceKind.Full, new HashSet<long>(), Stored(OtherKey), OtherKey,
            s_now);

        // Assert
        Assert.Equal(AgentRefusal.None, refusal);
    }

    [UnitFact]
    public void GivenAnAgentDevice_WhenItUploadsAnItemOfItsProject_ThenItIsAllowed()
    {
        // Act
        var created = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, null, ProjectKey, null);
        var changed = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, Stored(ProjectKey), ProjectKey, null);

        // Assert
        Assert.Equal(AgentRefusal.None, created);
        Assert.Equal(AgentRefusal.None, changed);
    }

    [UnitFact]
    public void GivenAnAgentDevice_WhenItUploadsWithAnotherKeyOrOverAnotherProjectsItem_ThenItIsOutsideItsProjects()
    {
        // Act
        var newElsewhere = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, null, OtherKey, null);
        var overOther = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, Stored(OtherKey), ProjectKey, null);
        var movedOut = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, Stored(ProjectKey), OtherKey, null);

        // Assert
        Assert.Equal(AgentRefusal.OutsideProjects, newElsewhere);
        Assert.Equal(AgentRefusal.OutsideProjects, overOther);
        Assert.Equal(AgentRefusal.OutsideProjects, movedOut);
    }

    [UnitFact]
    public void GivenAnAgentDevice_WhenItTrashesOrRestoresAnItemOfItsProject_ThenItIsADeletion()
    {
        // Act
        var trashing = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, Stored(ProjectKey), ProjectKey, s_now);
        var restoring = AgentDeviceRules.CheckUpload(DeviceKind.Agent, s_projects, Stored(ProjectKey, s_now), ProjectKey,
            null);

        // Assert
        Assert.Equal(AgentRefusal.Deletion, trashing);
        Assert.Equal(AgentRefusal.Deletion, restoring);
    }

    [UnitFact]
    public void GivenAnAgentDevice_WhenItAsksForAnItem_ThenItReceivesOnlyItsProjectsOnes()
    {
        // Act
        var own = AgentDeviceRules.MayReceive(DeviceKind.Agent, s_projects, ProjectKey);
        var other = AgentDeviceRules.MayReceive(DeviceKind.Agent, s_projects, OtherKey);
        var full = AgentDeviceRules.MayReceive(DeviceKind.Full, new HashSet<long>(), OtherKey);

        // Assert
        Assert.True(own);
        Assert.False(other);
        Assert.True(full);
    }

    [UnitTheory]
    [InlineData(DeviceKind.Full, AgentRefusal.None)]
    [InlineData(DeviceKind.Agent, AgentRefusal.Deletion)]
    public void GivenADevice_WhenItAsksToDeleteAnItemPermanently_ThenOnlyAFullDeviceMay(DeviceKind kind,
        AgentRefusal expected)
    {
        // Act
        var refusal = AgentDeviceRules.CheckDeletion(kind);

        // Assert
        Assert.Equal(expected, refusal);
    }
}
