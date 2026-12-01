using UnityEngine;

namespace TacticalGame
{
    [DefaultExecutionOrder(-5)]
    [RequireComponent(typeof(CharacterController), typeof(Health))]
    public sealed class PlayerController : MonoBehaviour
    {
        [Header("Move and look")]
        public float walkSpeed = 5f;
        public float sprintSpeed = 8f;
        public float jumpHeight = 1.1f;
        public float gravity = -24f;
        [Range(.3f, 5f)] public float sensitivity = 2f;
        public Camera viewCamera;
        public Health health;
        public Rifle rifle;
        public GameObject godViewAvatarPrefab;
        [Header("Interaction")]
        public float interactionDistance = 3.1f;
        public WorldInteractable Focus { get; private set; }
        public float TerminalProgress => terminalSeconds / ObjectiveTerminal.RestoreSeconds;
        public bool IsMoving { get; private set; }
        public Vector3 AimDirection => !BotDriven && GameSession.Instance != null && !GameSession.Instance.FirstPerson
            ? externalAimDirection : viewCamera.transform.forward;
        internal Camera DemoMapCamera { get; set; }
        public float Pitch => pitch;
        bool botDriven;
        // When true, a PlayerBot drives look/move/fire through ApplyControls, BotLook and Rifle; Update reads no Input.
        public bool BotDriven
        {
            get => botDriven;
            set
            {
                botDriven = value;
                if (!value && rifle != null) rifle.BotAiming = false;
            }
        }

        // Positive pitchDelta looks down (same sign as the transform's pitch).
        public void BotLook(float yawDelta, float pitchDelta)
        {
            transform.Rotate(0f, yawDelta, 0f);
            pitch = Mathf.Clamp(pitch + pitchDelta, -82f, 82f);
            viewCamera.transform.localRotation = Quaternion.Euler(pitch - kickPitch, 0f, kickRoll);
        }

        const int WorldRaycastMask = ~(1 << 2);
        CharacterController controller;
        GameObject godViewAvatar;
        Vector3 externalAimDirection;
        ObjectiveTerminal restoringTerminal;
        float terminalSeconds;
        float pitch;
        float verticalSpeed;
        float stepClock;
        float kickPitch, kickRoll;

        void Awake()
        {
            controller = GetComponent<CharacterController>();
            walkSpeed = CombatBalance.WalkSpeed;
            sprintSpeed = CombatBalance.SprintSpeed;
            if (health != null) { health.maximum = CombatBalance.MaxHealth; health.ResetHealth(); }
            externalAimDirection = transform.forward;
            sensitivity = PlayerPrefs.GetFloat("LookSensitivity", sensitivity);
        }

        void OnEnable() { if (health != null) health.Damaged += OnDamaged; }
        void OnDisable() { if (health != null) health.Damaged -= OnDamaged; }

        void OnDamaged(float amount)
        {
            kickPitch = 2f;
            kickRoll = kickRoll > 0f ? -3f : 3f;
        }

        void Update()
        {
            var game = GameSession.Instance;
            Focus = null;
            IsMoving = false;
            if (game == null || !game.CanControl)
            {
                CancelTerminalInteraction();
                if (kickPitch != 0f || kickRoll != 0f)
                {
                    kickPitch = kickRoll = 0f;
                    viewCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
                }
                return;
            }

            if (BotDriven)
            {
                float botRecovery = Mathf.Exp(-Time.deltaTime * 12f);
                kickPitch *= botRecovery;
                kickRoll *= botRecovery;
                viewCamera.transform.localRotation = Quaternion.Euler(pitch - kickPitch, 0f, kickRoll);
                return;
            }

            if (game.allowDemoInvulnerability && Input.GetKeyDown(KeyCode.G))
                health.invulnerable = !health.invulnerable;

            if (DemoMapCamera != null)
                AimFromMap(Input.mousePosition);
            else if (game.FirstPerson)
            {
                float mouseX = Input.GetAxisRaw("Mouse X") * sensitivity;
                float mouseY = Input.GetAxisRaw("Mouse Y") * sensitivity;
                transform.Rotate(0f, mouseX, 0f);
                pitch = Mathf.Clamp(pitch - mouseY, -82f, 82f);
                viewCamera.transform.localRotation = Quaternion.Euler(pitch - kickPitch, 0f, kickRoll);
            }

            float recovery = Mathf.Exp(-Time.deltaTime * 12f);
            kickPitch *= recovery;
            kickRoll *= recovery;

            float x = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
            float z = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            ApplyControls(new Vector2(x, z), Input.mousePosition, Input.GetKey(KeyCode.LeftShift),
                Input.GetKeyDown(KeyCode.Space), Input.GetKeyDown(KeyCode.E), Time.deltaTime,
                holdInteraction: Input.GetKey(KeyCode.E));
        }

        public void ApplyControls(Vector2 move, Vector2 pointer, bool sprint, bool jump, bool interact, float deltaTime,
            bool holdInteraction = false, WorldInteractable desiredInteraction = null)
        {
            var game = GameSession.Instance;
            Focus = null;
            IsMoving = false;
            if (game == null || !game.CanControl) { CancelTerminalInteraction(); return; }

            bool firstPerson = BotDriven || game.FirstPerson;
            var axes = firstPerson ? transform : game.ActiveCamera.transform;
            Vector3 forward = firstPerson ? axes.forward : Vector3.ProjectOnPlane(axes.up, Vector3.up).normalized;
            Vector3 right = firstPerson ? axes.right : Vector3.ProjectOnPlane(axes.right, Vector3.up).normalized;
            var movement = DemoMapCamera != null && !BotDriven ? MovementDirection(move.x, move.y)
                : Vector3.ClampMagnitude(right * move.x + forward * move.y, 1f);
            bool precisionAim = rifle.IsAiming && firstPerson;
            sprint &= !precisionAim;
            float speed = sprint ? sprintSpeed : walkSpeed;
            if (precisionAim) speed *= .65f;
            if (controller.isGrounded)
            {
                verticalSpeed = -2f;
                if (jump) verticalSpeed = Mathf.Sqrt(jumpHeight * -2f * gravity);
            }
            verticalSpeed += gravity * deltaTime;
            controller.Move((movement * speed + Vector3.up * verticalSpeed) * deltaTime);
            IsMoving = movement.sqrMagnitude > .01f && controller.isGrounded;
            if (IsMoving)
            {
                stepClock -= deltaTime;
                if (stepClock <= 0f) { GameAudio.Instance.Footstep(); stepClock = sprint ? .28f : .43f; }
            }

            if (firstPerson) Focus = FindInteractable(viewCamera.transform.forward);
            else AimFromExternalView(game, pointer);
            bool botInteracting = desiredInteraction != null && Focus == desiredInteraction;
            UpdateInteraction(Focus, interact || botInteracting, holdInteraction || botInteracting, deltaTime);
            if (transform.position.y < -8f) health.TakeDamage(health.maximum);
        }

        // Callers supply the item they can currently reach and are targeting.
        public void UpdateInteraction(WorldInteractable item, bool pressed, bool held, float deltaTime)
        {
            if (GameSession.Instance == null || !GameSession.Instance.CanControl)
            {
                CancelTerminalInteraction();
                return;
            }
            if (held && item is ObjectiveTerminal terminal && !terminal.Completed)
            {
                if (restoringTerminal != terminal)
                {
                    terminalSeconds = 0f;
                    restoringTerminal = terminal;
                }
                terminalSeconds += Mathf.Max(0f, deltaTime);
                if (terminalSeconds >= ObjectiveTerminal.RestoreSeconds)
                {
                    terminal.FinishRestoring();
                    CancelTerminalInteraction();
                }
                return;
            }
            CancelTerminalInteraction();
            if (pressed && item != null && !(item is ObjectiveTerminal)) item.Interact(this);
        }

        internal void CancelTerminalInteraction()
        {
            restoringTerminal = null;
            terminalSeconds = 0f;
        }

        public void ShowGodViewAvatar(bool shown)
        {
            if (shown && godViewAvatar == null && godViewAvatarPrefab != null)
                godViewAvatar = Instantiate(godViewAvatarPrefab, transform, false);
            if (godViewAvatar != null && godViewAvatar.activeSelf != shown)
                godViewAvatar.SetActive(shown);
        }

        void AimFromExternalView(GameSession game, Vector2 pointer)
        {
            Camera camera = game.ActiveCamera;
            Ray ray = camera.ScreenPointToRay(pointer);
            Vector3 eye = viewCamera.transform.position;
            var aimPlane = new Plane(Vector3.up, eye);
            Vector3 aimPoint = aimPlane.Raycast(ray, out float distance) ? ray.GetPoint(distance) : eye + transform.forward;
            bool picked = TryPickFromExternalView(game, ray, camera.farClipPlane, out var hit);
            var target = picked ? hit.collider.GetComponentInParent<TargetDummy>() : null;
            if (target != null && target.IsAlive) aimPoint = hit.collider.bounds.center;
            else if (picked && game.GodView) aimPoint = hit.point;

            Vector3 flat = Vector3.ProjectOnPlane(aimPoint - eye, Vector3.up);
            if (flat.sqrMagnitude > .01f) transform.rotation = Quaternion.LookRotation(flat);
            Vector3 aim = aimPoint - viewCamera.transform.position;
            externalAimDirection = aim.sqrMagnitude > .01f ? aim.normalized : transform.forward;
            if (!picked) return;

            var item = hit.collider.GetComponentInParent<WorldInteractable>();
            if (item != null && FindInteractable(hit.collider.bounds.center - viewCamera.transform.position) == item)
                Focus = item;
        }

        static bool TryPickFromExternalView(GameSession game, Ray ray, float range, out RaycastHit hit)
        {
            if (!Physics.Raycast(ray, out hit, range, WorldRaycastMask, QueryTriggerInteraction.Ignore)) return false;
            if (!game.IsViewCeiling(hit.collider)) return true;

            // Only the cursor ignores the hidden ceiling. Shots and interactions still start at the player.
            float closest = float.PositiveInfinity;
            foreach (var candidate in Physics.RaycastAll(ray, range, WorldRaycastMask, QueryTriggerInteraction.Ignore))
            {
                if (candidate.distance >= closest || game.IsViewCeiling(candidate.collider)) continue;
                closest = candidate.distance;
                hit = candidate;
            }
            return !float.IsPositiveInfinity(closest);
        }

        WorldInteractable FindInteractable(Vector3 direction)
        {
            return Physics.Raycast(viewCamera.transform.position, direction.normalized, out var hit,
                interactionDistance, WorldRaycastMask, QueryTriggerInteraction.Ignore)
                ? hit.collider.GetComponentInParent<WorldInteractable>() : null;
        }

        internal Vector3 MovementDirection(float right, float forward)
        {
            var basis = DemoMapCamera != null ? DemoMapCamera.transform : transform;
            var along = Vector3.ProjectOnPlane(basis.forward, Vector3.up).normalized;
            var across = Vector3.Cross(Vector3.up, along);
            return Vector3.ClampMagnitude(across * right + along * forward, 1f);
        }

        internal void AimFromMap(Vector3 screenPoint)
        {
            var ray = DemoMapCamera.ScreenPointToRay(screenPoint);
            var ground = new Plane(Vector3.up, transform.position);
            if (ground.Raycast(ray, out float distance))
            {
                Vector3 towardCursor = ray.GetPoint(distance) - transform.position;
                towardCursor.y = 0f;
                if (towardCursor.sqrMagnitude > .04f)
                    transform.rotation = Quaternion.LookRotation(towardCursor);
            }
            viewCamera.transform.localRotation = Quaternion.identity;
        }

        public void SetSensitivity(float value)
        {
            sensitivity = value;
            PlayerPrefs.SetFloat("LookSensitivity", value);
        }
    }
}
