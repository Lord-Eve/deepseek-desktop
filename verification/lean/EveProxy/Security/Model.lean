/-
  Trust boundary of the local API.

  Every listener binds to loopback; every C# gateway handler first runs `GatewayHost.CheckLocalAccessAsync`
  (local API key, then cross-origin rejection, then readiness); the Rust engine receives the local API key
  for /v1 calls and a per-launch admin JWT for /admin calls only. The facts about the code come from
  `verification/extract_architecture.py`; this file states the rules and proves what the admission
  pipeline guarantees.
-/
namespace EveProxy.Security

/-! ### Listeners -/

inductive Address where
  | loopback
  | other (expression : String)
  deriving Repr, DecidableEq

structure ListenerSite where
  file : String
  api : String
  address : Address
  deriving Repr, DecidableEq

/-- Listener kinds that must be found in the code. If a refactor hides one from the extractor, conformance
    fails instead of silently checking fewer sites. -/
def requiredListenerApis : List String := ["Kestrel.Listen", "TcpListener", "engine.toml [server] host"]

def ListenersLoopback (ls : List ListenerSite) : Prop :=
  (∀ api ∈ requiredListenerApis, api ∈ ls.map (·.api)) ∧ ∀ l ∈ ls, l.address = .loopback

/-! ### Admission pipeline of the C# gateways -/

inductive Check where
  /-- `Authorization: Bearer <local API key>`, compared in fixed time. -/
  | bearer
  /-- Requests with an `Origin` header (browser pages) are rejected. -/
  | origin
  /-- Requests before startup finished are rejected. -/
  | ready
  deriving Repr, DecidableEq

def Check.status : Check → Nat
  | .bearer => 401
  | .origin => 403
  | .ready => 503

/-- What a request carries. Header values are compared as UTF-8 bytes in the code; UTF-8 is injective,
    so comparing the strings is equivalent. -/
structure Request where
  authorization : String
  hasOrigin : Bool

structure GatewayState where
  apiKey : String
  ready : Bool

def Check.passes (s : GatewayState) (r : Request) : Check → Bool
  | .bearer => r.authorization == "Bearer " ++ s.apiKey
  | .origin => !r.hasOrigin
  | .ready => s.ready

inductive Verdict where
  | reject (status : Nat)
  | accept
  deriving Repr, DecidableEq

/-- `CheckLocalAccessAsync`: the first failing check decides the response. -/
def admission (order : List Check) (s : GatewayState) (r : Request) : Verdict :=
  match order.find? (fun c => !c.passes s r) with
  | some c => .reject c.status
  | none => .accept

theorem admission_accept_iff (order : List Check) (s : GatewayState) (r : Request) :
    admission order s r = .accept ↔ ∀ c ∈ order, c.passes s r = true := by
  unfold admission
  cases h : order.find? (fun c => !c.passes s r) with
  | some c =>
    have hc := List.find?_some h
    have hm := List.mem_of_find?_eq_some h
    simp only [reduceCtorEq, false_iff, Classical.not_forall]
    exact ⟨c, hm, by simpa using hc⟩
  | none =>
    simp only [true_iff]
    intro c hc
    have := List.find?_eq_none.mp h c hc
    simpa using this

/-- Pipelines that perform all three checks. -/
def Complete (order : List Check) : Prop := Check.bearer ∈ order ∧ Check.origin ∈ order ∧ Check.ready ∈ order

/-- Soundness: an admitted request carried the exact local API key, came from no browser page, and arrived
    after startup finished. -/
theorem admitted_sound {order : List Check} (hc : Complete order) {s : GatewayState} {r : Request}
    (h : admission order s r = .accept) :
    r.authorization = "Bearer " ++ s.apiKey ∧ r.hasOrigin = false ∧ s.ready = true := by
  have all := (admission_accept_iff order s r).mp h
  have hb := all _ hc.1
  have ho := all _ hc.2.1
  have hr := all _ hc.2.2
  simp only [Check.passes, beq_iff_eq, Bool.not_eq_true'] at hb ho hr
  exact ⟨hb, ho, hr⟩

/-- Completeness: a correct local client is never turned away once the gateway is ready. -/
theorem admitted_complete (order : List Check) {s : GatewayState} {r : Request}
    (hk : r.authorization = "Bearer " ++ s.apiKey) (ho : r.hasOrigin = false) (hr : s.ready = true) :
    admission order s r = .accept := by
  refine (admission_accept_iff order s r).mpr ?_
  intro c _
  cases c <;> simp [Check.passes, hk, ho, hr]

/-- No oracle: when the key check comes first, a caller without the local API key receives the same 401
    whatever the readiness or the Origin header, so it learns nothing about the service. -/
theorem unauthenticated_indistinguishable {rest : List Check} {s s' : GatewayState} {r r' : Request}
    (hk : s.apiKey = s'.apiKey) (ha : r.authorization = r'.authorization)
    (bad : r.authorization ≠ "Bearer " ++ s.apiKey) :
    admission (.bearer :: rest) s r = .reject 401 ∧ admission (.bearer :: rest) s' r' = .reject 401 := by
  have hb : (r.authorization == "Bearer " ++ s.apiKey) = false := by simpa using bad
  have hb' : (r'.authorization == "Bearer " ++ s'.apiKey) = false := by
    rw [← ha, ← hk]; exact hb
  constructor <;> simp [admission, List.find?, Check.passes, Check.status, hb, hb']

/-- A browser page that somehow holds the key still cannot use the API, ready or not. -/
theorem browser_rejected {s : GatewayState} {r : Request}
    (hk : r.authorization = "Bearer " ++ s.apiKey) (ho : r.hasOrigin = true) :
    admission [.bearer, .origin, .ready] s r = .reject 403 := by
  simp [admission, List.find?, Check.passes, Check.status, hk, ho]

/-! ### Gateway handlers and engine credentials -/

structure GatewayHandler where
  gateway : String
  /-- `CheckLocalAccessAsync` runs before the handler reads the request or writes a response. -/
  guardedFirst : Bool
  /-- The guard is given `settings.ApiKey`. -/
  checksLocalKey : Bool
  /-- The guard is given the `ready` flag. -/
  checksReady : Bool
  deriving Repr, DecidableEq

def GatewaysGuarded (gs : List GatewayHandler) : Prop :=
  gs ≠ [] ∧ ∀ g ∈ gs, g.guardedFirst = true ∧ g.checksLocalKey = true ∧ g.checksReady = true

inductive Credential where
  | localApiKey
  | adminJwt
  deriving Repr, DecidableEq

/-- A request the desktop sends to the engine: the string literals of its path and the credential. -/
structure EngineRequest where
  paths : List String
  credential : Credential
  deriving Repr, DecidableEq

/-- `s` starts with `pre` (on characters, so that `decide` can evaluate it). -/
def hasPrefix (pre s : String) : Bool := pre.toList.isPrefixOf s.toList

def isAdminPath (p : String) : Bool := hasPrefix "/admin/" p
def isApiPath (p : String) : Bool := hasPrefix "/v1/" p

/-- The admin JWT only goes to /admin/ endpoints and the local API key only to /v1/ endpoints. -/
def CredentialSeparation (rs : List EngineRequest) : Prop :=
  rs ≠ [] ∧ ∀ r ∈ rs, r.paths ≠ [] ∧
    (r.credential = .adminJwt → ∀ p ∈ r.paths, isAdminPath p = true) ∧
    (r.credential = .localApiKey → ∀ p ∈ r.paths, isApiPath p = true)

structure EngineConfigFacts where
  /-- `cors_origins` written to the engine TOML. -/
  corsOrigins : List String
  /-- `[admin] password_hash`: a value that is not a valid hash disables the engine's web login. -/
  adminPasswordHash : String
  /-- Random bytes of the per-launch admin JWT secret. -/
  adminSecretBytes : Nat
  /-- Random bytes of a generated local API key. -/
  apiKeyBytes : Nat
  /-- Status calls to C# gateways are in-process: gateway sources contain no "/admin" route. -/
  gatewayAdminRoutes : List String
  /-- `EngineHost.Request` sends `AdminToken.Create(secret)` when `admin` is set and the local API key
      otherwise, so the credential of each request site is determined by its `admin` argument. -/
  adminFlagSelectsJwt : Bool
  deriving Repr, DecidableEq

def EngineHardened (e : EngineConfigFacts) : Prop :=
  e.corsOrigins = [] ∧ hasPrefix "!" e.adminPasswordHash = true ∧ e.adminSecretBytes ≥ 32 ∧
  e.apiKeyBytes ≥ 16 ∧ e.gatewayAdminRoutes = [] ∧ e.adminFlagSelectsJwt = true

/-! ### Decidability, so the rules can be checked by `decide` -/

instance (x : List ListenerSite) : Decidable (ListenersLoopback x) := by unfold ListenersLoopback; infer_instance
instance (x : List Check) : Decidable (Complete x) := by unfold Complete; infer_instance
instance (x : List GatewayHandler) : Decidable (GatewaysGuarded x) := by unfold GatewaysGuarded; infer_instance
instance (x : List EngineRequest) : Decidable (CredentialSeparation x) := by unfold CredentialSeparation; infer_instance
instance (x : EngineConfigFacts) : Decidable (EngineHardened x) := by unfold EngineHardened; infer_instance

end EveProxy.Security
