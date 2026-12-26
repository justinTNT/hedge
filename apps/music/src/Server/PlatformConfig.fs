module Server.PlatformConfig

type Plan = Free | Pro
type Capability = CatalogueExport

let platform : Hedge.Manifest.Config<Plan, Capability> =
    { Plans = [ Free, []; Pro, [ CatalogueExport ] ]
      PaymentArrangements = [ Hedge.Manifest.NoPayments ]
      SupportWindowDays = 90 }
