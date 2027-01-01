module Models.Address

/// A name as it stands in an address: lower case, with a hyphen for each run of anything that is
/// not a letter or a digit ("Shooters, Fishers and Farmers" is "shooters-fishers-and-farmers").
/// It is scripts/build_seed.py's `slug`, which made the electorates' addresses; a party has no
/// address kept for it, so the server and the page each make it from the party's name with this.
let slug (name: string) : string =
    System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant (), "[^a-z0-9]+", "-").Trim '-'
