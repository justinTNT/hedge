module Server.PlatformConfig

type Plan = Free | Pro
type Capability = EntryImages

let platform : Hedge.Manifest.Config<Plan, Capability> =
    { Plans = [ Free, []; Pro, [ EntryImages ] ]
      Admission = [ Hedge.Manifest.AppOwn; Hedge.Manifest.OwnerOnly ]
      FeatureRequirements = [ "entryImages", EntryImages ]
      PaymentArrangements = [ Hedge.Manifest.NoPayments ]
      SupportWindowDays = 90 }
