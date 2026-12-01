// Fixture for tests/MmoEngine.SimCore.Vehicles.Tests/License/NuGetCollectorTests.cs (spec 016, FR-031): a cut-down
// stand-in for the _framework/dotnet.js that a browser host's publish writes. .NET 10 embeds the boot manifest in the
// loader between two comment markers, and the license scan's browser collector reads the published assemblies from
// it (contracts/license-scan.md, Collectors). Fixture.Alpha, Fixture.FileLicense and Fixture.Gamma are listed;
// Fixture.Beta's assembly was trimmed away, so it is not. The hashes are placeholders. Only the text is read;
// nothing imports this file.
const loader = {
    config: null,
    withConfig(config) {
        this.config = config;
        return this;
    },
};
const dotnet = loader.withConfig(/*json-start*/{
  "mainAssemblyName": "MmoEngine.SimCore.Vehicles.Fixture.Host",
  "resources": {
    "hash": "sha256-bGljZW5zZSBzY2FuIGZpeHR1cmUgYm9vdCBtYW5pZmVzdA==",
    "jsModuleNative": [
      {
        "name": "dotnet.native.kakcbpgnoi.js"
      }
    ],
    "jsModuleRuntime": [
      {
        "name": "dotnet.runtime.v2rwe8u38b.js"
      }
    ],
    "wasmNative": [
      {
        "name": "dotnet.native.fdp95x8kng.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      }
    ],
    "coreAssembly": [
      {
        "virtualPath": "System.Private.CoreLib.wasm",
        "name": "System.Private.CoreLib.2kv5b1q4gv.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "System.Runtime.InteropServices.JavaScript.wasm",
        "name": "System.Runtime.InteropServices.JavaScript.r8sucgoam9.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      }
    ],
    "assembly": [
      {
        "virtualPath": "Fixture.Alpha.wasm",
        "name": "Fixture.Alpha.q3k1x9a2bc.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "Fixture.FileLicense.wasm",
        "name": "Fixture.FileLicense.m4n8p2r6st.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "Fixture.Gamma.wasm",
        "name": "Fixture.Gamma.w7y5z3v1uq.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "System.IO.Hashing.wasm",
        "name": "System.IO.Hashing.x8z6mup4sz.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "MmoEngine.SimCore.wasm",
        "name": "MmoEngine.SimCore.a0eeztrxtm.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      },
      {
        "virtualPath": "MmoEngine.SimCore.Vehicles.Fixture.Host.wasm",
        "name": "MmoEngine.SimCore.Vehicles.Fixture.Host.mjw9736tm5.wasm",
        "hash": "sha256-cGxhY2Vob2xkZXI=",
        "cache": "force-cache"
      }
    ]
  },
  "debugLevel": 0,
  "linkerEnabled": true,
  "globalizationMode": "invariant"
}/*json-end*/);
export { dotnet as default, dotnet };
