module Server.Composition

// This app's own routes, bound once. Each field of the generated Server.RouteContract.Handlers
// is the handler that answers that endpoint, closed over this Worker's Env; the Worker hands
// the record to Server.Routes.dispatch. An endpoint added to Models/Api.fs needs its line
// here: until it has one, this file does not compile.

open Server.Env

let bind (env: Env) : Server.RouteContract.Handlers =
    { exportCatalogue = fun () -> Server.Handlers.exportCatalogue env
      getAlbums = fun () -> Server.Handlers.getAlbums env }
