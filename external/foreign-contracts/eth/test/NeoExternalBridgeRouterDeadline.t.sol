// SPDX-License-Identifier: MIT
pragma solidity ^0.8.24;

import "forge-std/Test.sol";
import "../src/NeoExternalBridgeRouter.sol";

/// @notice Regression suite for the outbound-deadline gap recorded in
///         docs/audit/full-coverage-audit-2026-12-12.md as
///         `[ETH-OUTBOUND-DEADLINE]`.
///
///         The Eth router accepted an already-expired `deadline` on
///         `lockETHAndSend` / `lockERC20AndSend`, while both sibling
///         implementations reject it:
///           * Solana `lock_sol_and_send` -> `require!(deadline > now, PastDeadline)`
///           * Neo    `Send`             -> `deadlineUnixSeconds <= nowSec` throws
///
///         Every assertion below states the CORRECT behaviour, so each test
///         fails against the pre-fix router — that failure is the proof of
///         reachability.
/// @dev Minimal standard ERC-20 — this suite is about the deadline
///      guard, so the token must not carry any other quirk.
contract MockERC20 {
    string public name = "Mock";
    uint8 public decimals = 18;
    mapping(address => uint256) public balanceOf;
    mapping(address => mapping(address => uint256)) public allowance;

    function mint(address to, uint256 amount) external {
        balanceOf[to] += amount;
    }

    function approve(address spender, uint256 amount) external returns (bool) {
        allowance[msg.sender][spender] = amount;
        return true;
    }

    function transfer(address to, uint256 amount) external returns (bool) {
        balanceOf[msg.sender] -= amount;
        balanceOf[to] += amount;
        return true;
    }

    function transferFrom(address from, address to, uint256 amount) external returns (bool) {
        allowance[from][msg.sender] -= amount;
        balanceOf[from] -= amount;
        balanceOf[to] += amount;
        return true;
    }
}

contract NeoExternalBridgeRouterDeadlineTest is Test {
    uint32 constant ETH_SEPOLIA = 0xE0000002;
    uint32 constant NEO_L2 = 1099;
    address constant NATIVE_ASSET_SENTINEL =
        address(uint160(0xEeeeeEeeeEeEeeEeEeEeeEEEeeeeEeeeeeeeEEeE));

    NeoExternalBridgeRouter router;
    MockERC20 token;

    function setUp() public {
        router = new NeoExternalBridgeRouter(ETH_SEPOLIA, address(this));
        token = new MockERC20();
    }

    // ─── the defect, stated as a permanent liveness failure ──────────────

    /// @notice An already-expired deadline must be refused at lock time.
    ///         Pre-fix the router accepted it, emitted a `Locked` event
    ///         carrying that expired deadline, and the watcher forwarded it
    ///         verbatim to Neo — whose `ApplyPayout` rejects it with
    ///         "payout past deadline". The watcher classifies that FAULT as
    ///         `VerifierRejected` (not `AlreadyConsumed`), so the daemon
    ///         retries it forever with `in_flight` retained: the whole
    ///         chain's queue is head-of-line blocked, and this router has no
    ///         recovery path for a locked balance, so the funds never move.
    ///         One wei plus gas is enough to wedge a chain.
    function test_LockETH_RejectsAlreadyExpiredDeadline() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);

        vm.expectRevert("deadline already expired");
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 999_999);
    }

    /// @notice Same guard on the ERC-20 leg.
    function test_LockERC20_RejectsAlreadyExpiredDeadline() public {
        vm.warp(1_000_000);
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        vm.expectRevert("deadline already expired");
        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 999_999);
    }

    /// @notice `deadline == block.timestamp` must be refused too. Both
    ///         siblings are strict (`deadline > now`), so an equal value is
    ///         already expired by the time the message could be relayed.
    function test_LockETH_RejectsDeadlineEqualToNow() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);

        vm.expectRevert("deadline already expired");
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 1_000_000);
    }

    /// @notice The rejected call must leave no trace — no custody, no
    ///         accounting, no nonce burn. A guard that reverted after
    ///         allocating the nonce would silently skip a nonce.
    function test_LockETH_ExpiredDeadline_LeavesNoStateBehind() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);

        vm.expectRevert("deadline already expired");
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 1);

        assertEq(address(this).balance, 1 ether, "sender must keep the ETH");
        assertEq(address(router).balance, 0, "router must hold nothing");
        assertEq(router.lockedBalances(NATIVE_ASSET_SENTINEL), 0, "no accounting");
        assertEq(router.outboundNonces(NEO_L2), 0, "no nonce burned");
    }

    /// @notice Same no-state guarantee on the ERC-20 leg — the token must
    ///         not have moved and the allowance must be intact.
    function test_LockERC20_ExpiredDeadline_LeavesNoStateBehind() public {
        vm.warp(1_000_000);
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        vm.expectRevert("deadline already expired");
        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 1);

        assertEq(token.balanceOf(address(this)), 1000, "sender must keep the tokens");
        assertEq(token.balanceOf(address(router)), 0, "router must hold nothing");
        assertEq(token.allowance(address(this), address(router)), 1000, "allowance intact");
        assertEq(router.lockedBalances(address(token)), 0, "no accounting");
        assertEq(router.outboundNonces(NEO_L2), 0, "no nonce burned");
    }

    // ─── the guard must not over-reject ──────────────────────────────────

    /// @notice `deadline == 0` means "no deadline" and must keep working.
    ///         This is what every pre-existing test passes.
    function test_LockETH_AcceptsZeroDeadline() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);

        uint64 nonce =
            router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 0);

        assertEq(nonce, 1, "zero deadline must still lock");
        assertEq(router.lockedBalances(NATIVE_ASSET_SENTINEL), 1 ether);
    }

    function test_LockERC20_AcceptsZeroDeadline() public {
        vm.warp(1_000_000);
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        uint64 nonce =
            router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 0);

        assertEq(nonce, 1, "zero deadline must still lock");
        assertEq(router.lockedBalances(address(token)), 1000);
    }

    /// @notice A deadline strictly in the future must still be accepted —
    ///         the guard must not turn the field into a no-op.
    function test_LockETH_AcceptsFutureDeadline() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);

        uint64 nonce =
            router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 1_000_001);

        assertEq(nonce, 1, "future deadline must lock");
        assertEq(router.lockedBalances(NATIVE_ASSET_SENTINEL), 1 ether);
    }

    function test_LockERC20_AcceptsFutureDeadline() public {
        vm.warp(1_000_000);
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        uint64 nonce = router.lockERC20AndSend(
            NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 1_000_001
        );

        assertEq(nonce, 1, "future deadline must lock");
        assertEq(router.lockedBalances(address(token)), 1000);
    }

    /// @notice The emitted event must carry the deadline unchanged — the
    ///         guard adds validation, it must not rewrite the wire value.
    function test_LockETH_EmitsFutureDeadlineVerbatim() public {
        vm.warp(1_000_000);
        vm.deal(address(this), 1 ether);
        uint64 deadline = 1_900_000_000;

        vm.expectEmit(true, true, true, true, address(router));
        emit NeoExternalBridgeRouter.Locked(
            ETH_SEPOLIA,
            NEO_L2,
            1,
            address(this),
            bytes20(uint160(0xDEAD)),
            NATIVE_ASSET_SENTINEL,
            1 ether,
            "",
            deadline
        );
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", deadline);
    }
}
