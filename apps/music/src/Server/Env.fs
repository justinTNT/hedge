module Server.Env

open Hedge.Workers

type Env = {
    Caller: Hedge.Platform.Caller<PlatformConfig.Plan, PlatformConfig.Capability> option
    DB: D1Database
    EVENTS: DurableObjectNamespace
    BLOBS: R2Bucket
    ADMIN_KEY: string
    ENVIRONMENT: string
}
