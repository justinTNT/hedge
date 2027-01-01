module Server.Env

open Hedge.Workers

type Env = {
    Caller: Hedge.Platform.Caller option
    Instance: Hedge.Platform.Instance<PlatformConfig.Plan, PlatformConfig.Capability>
    DB: D1Database
    EVENTS: DurableObjectNamespace
    BLOBS: R2Bucket
    ADMIN_KEY: string
    ENVIRONMENT: string
}
