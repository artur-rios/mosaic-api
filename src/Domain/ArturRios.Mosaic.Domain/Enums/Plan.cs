namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>The paid plans of the hosted server (System Requirements Document §4.9.1).</summary>
public enum Plan
{
    /// <summary>1 GB of storage, items up to 50 MB.</summary>
    Sync,

    /// <summary>10 GB of storage, items up to 200 MB.</summary>
    SyncPlus,

    /// <summary>100 GB of storage, items up to 200 MB.</summary>
    SyncPro
}
