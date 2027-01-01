module Server.Composition

// This app's own routes, bound once. Each field of the generated Server.RouteContract.Handlers
// is the handler that answers that endpoint, closed over this Worker's Env; the Worker hands
// the record to Server.Routes.dispatch. An endpoint added to Models/Api.fs needs its line
// here: until it has one, this file does not compile.

open Server.Env

let bind (env: Env) : Server.RouteContract.Handlers =
    { importPortraits = Server.Handlers.importPortraits env
      withdrawElection = Server.Handlers.withdrawElection env
      importElection = Server.Handlers.importElection env
      getParty = fun id query -> Server.Handlers.getParty id query env
      getElectorate = fun id -> Server.Handlers.getElectorate id env
      getJurisdiction = fun id -> Server.Handlers.getJurisdiction id env
      getIndex = fun () -> Server.Handlers.getIndex env }
