module Server.Env

open Hedge.Workers

type Env = {
    DB: D1Database
    EVENTS: DurableObjectNamespace
    BLOBS: R2Bucket
    ADMIN_KEY: string
    /// The flarecam2 Worker whose /api/log is projected into the calendar (Server.Flare): a service binding.
    FLARECAM: ServiceBinding
    /// Public base URL of the camera pictures; a period's first frame is shown from here.
    FLARECAM_PICTURES: string
    // What the deployment sets for guest signing (GUEST_* and ENVIRONMENT), for sign-in (OAUTH_SECRET and
    // each provider's <NAME>_CLIENT_ID and <NAME>_CLIENT_SECRET) and for email (EMAIL_PROVIDER,
    // EMAIL_FROM and the chosen sender's own) is not declared here. The framework reads those itself,
    // under the names it documents (Hedge.GuestSession.fromEnv, Hedge.Router.signInFromEnv,
    // Hedge.Email.senderFromEnv), and Server.IdentityConfig hands them to the identity module.
}
