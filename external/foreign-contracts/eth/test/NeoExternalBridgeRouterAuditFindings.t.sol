// SPDX-License-Identifier: MIT
pragma solidity ^0.8.24;

import "forge-std/Test.sol";
import "../src/NeoExternalBridgeRouter.sol";

/// @notice ERC-20 that takes a cut on every transfer (fee-on-transfer).
///         Real-world examples: STA, PAXG (fee variant), many reflection tokens.
///         The router receives LESS than the requested `amount`.
contract FeeOnTransferERC20 {
    string public name = "FeeToken";
    uint8 public decimals = 18;
    uint256 public totalSupply;
    mapping(address => uint256) public balanceOf;
    mapping(address => mapping(address => uint256)) public allowance;

    /// 100 bps = 1% skimmed on every movement.
    uint256 public constant FEE_BPS = 100;

    function mint(address to, uint256 amount) external {
        balanceOf[to] += amount;
        totalSupply += amount;
    }

    function approve(address spender, uint256 amount) external returns (bool) {
        allowance[msg.sender][spender] = amount;
        return true;
    }

    function _move(address from, address to, uint256 amount) private {
        uint256 fee = (amount * FEE_BPS) / 10_000;
        balanceOf[from] -= amount;
        balanceOf[to] += amount - fee;
        // The fee is burned (leaves circulation entirely).
        totalSupply -= fee;
    }

    function transfer(address to, uint256 amount) external returns (bool) {
        _move(msg.sender, to, amount);
        return true;
    }

    function transferFrom(address from, address to, uint256 amount) external returns (bool) {
        allowance[from][msg.sender] -= amount;
        _move(from, to, amount);
        return true;
    }
}

/// @notice USDT-style ERC-20: `transfer` / `transferFrom` return NOTHING.
///         The real Tether contract on Ethereum has this exact shape, so a
///         router that ABI-decodes a `bool` return reverts on every call.
contract NoReturnERC20 {
    string public name = "NoReturn";
    uint8 public decimals = 6;
    uint256 public totalSupply;
    mapping(address => uint256) public balanceOf;
    mapping(address => mapping(address => uint256)) public allowance;

    function mint(address to, uint256 amount) external {
        balanceOf[to] += amount;
        totalSupply += amount;
    }

    function approve(address spender, uint256 amount) external {
        allowance[msg.sender][spender] = amount;
    }

    /// @dev No return value — matches USDT's ABI.
    function transfer(address to, uint256 amount) external {
        balanceOf[msg.sender] -= amount;
        balanceOf[to] += amount;
    }

    /// @dev No return value — matches USDT's ABI.
    function transferFrom(address from, address to, uint256 amount) external {
        allowance[from][msg.sender] -= amount;
        balanceOf[from] -= amount;
        balanceOf[to] += amount;
    }
}

/// @notice Contract wallet whose `receive()` costs more than the router's
///         hard-coded 30_000 gas stipend. Two cold SSTOREs alone are ~44k.
///         Gnosis Safe / Argent / Safe4337 fallbacks are in this class.
contract GasHeavyReceiver {
    uint256 public slotA;
    uint256 public slotB;

    receive() external payable {
        slotA = 1;
        slotB = 2;
    }
}

/// @notice Regression suite for the `[DEFERRED-NO-LOCAL-FORGE]` findings
///         recorded in docs/audit/full-coverage-audit-2026-12-12.md.
///         Each test asserts the CORRECT behaviour, so each one fails
///         against the pre-fix router — that failure is the proof of
///         reachability, not a flaky test.
contract NeoExternalBridgeRouterAuditFindingsTest is Test {
    uint32 constant ETH_SEPOLIA = 0xE0000002;
    uint32 constant NEO_L2 = 1099;
    address constant NATIVE_ASSET_SENTINEL =
        address(uint160(0xEeeeeEeeeEeEeeEeEeEeeEEEeeeeEeeeeeeeEEeE));

    NeoExternalBridgeRouter router;

    uint256 priv0 = 0x1111111111111111111111111111111111111111111111111111111111111111;
    uint256 priv1 = 0x2222222222222222222222222222222222222222222222222222222222222222;
    uint256 priv2 = 0x3333333333333333333333333333333333333333333333333333333333333333;
    address signer0;
    address signer1;
    address signer2;

    function setUp() public {
        signer0 = vm.addr(priv0);
        signer1 = vm.addr(priv1);
        signer2 = vm.addr(priv2);

        router = new NeoExternalBridgeRouter(ETH_SEPOLIA, address(this));

        address[] memory committee = new address[](3);
        committee[0] = signer0;
        committee[1] = signer1;
        committee[2] = signer2;
        router.setCommittee(committee, 2);
    }

    // ─── H-3a: fee-on-transfer accounting ────────────────────────────────

    /// @notice `lockedBalances` must never claim more custody than the router
    ///         actually holds. With a fee-on-transfer token the router receives
    ///         less than the requested `amount`, so crediting the requested
    ///         amount makes the bridge insolvent: the last withdrawer cannot be
    ///         paid, and every earlier withdrawer is paid out of a later
    ///         user's deposit.
    function test_LockERC20_FeeOnTransfer_CreditsActualCustody() public {
        FeeOnTransferERC20 token = new FeeOnTransferERC20();
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 0);

        uint256 custody = token.balanceOf(address(router));
        uint256 claimed = router.lockedBalances(address(token));

        assertLt(custody, 1000, "fixture sanity: fee-on-transfer must deliver less than requested");
        assertEq(claimed, custody, "lockedBalances must equal actual custody");
    }

    /// @notice The same defect expressed as a user-visible loss: two independent
    ///         depositors each lock 1000 of a 1%-fee token. Pre-fix the router
    ///         held 1980 while the books said 2000, so the second withdrawal of
    ///         1000 could not be honoured and that user's funds were gone.
    ///         Post-fix the books must equal custody.
    function test_LockERC20_FeeOnTransfer_TwoDepositorsStaySolvent() public {
        FeeOnTransferERC20 token = new FeeOnTransferERC20();

        address alice = address(0xA11CE);
        address bob = address(0xB0B);

        token.mint(alice, 1000);
        token.mint(bob, 1000);

        vm.startPrank(alice);
        token.approve(address(router), 1000);
        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xA11CE)), address(token), 1000, "", 0);
        vm.stopPrank();

        vm.startPrank(bob);
        token.approve(address(router), 1000);
        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xB0B)), address(token), 1000, "", 0);
        vm.stopPrank();

        uint256 custody = token.balanceOf(address(router));
        uint256 claimed = router.lockedBalances(address(token));

        // The router physically holds 1980 (2 x 1000 minus 1% each).
        assertEq(custody, 1980, "fixture sanity: 2 x 1000 minus 1% each");
        // The books must claim exactly what is held — never more.
        assertEq(claimed, custody, "accounting must equal custody");
        assertLe(claimed, custody, "solvency invariant: claimed <= custody");
    }

    // ─── H-3b: non-standard (no-return) ERC-20 ───────────────────────────

    /// @notice USDT returns nothing from `transferFrom`. A router that
    ///         ABI-decodes a `bool` reverts, so the largest stablecoin on
    ///         Ethereum cannot be bridged at all.
    function test_LockERC20_NoReturnToken_IsBridgeable() public {
        NoReturnERC20 token = new NoReturnERC20();
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);

        uint64 nonce =
            router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 0);

        assertEq(nonce, 1, "lock must allocate a nonce");
        assertEq(token.balanceOf(address(router)), 1000, "router must hold the tokens");
        assertEq(router.lockedBalances(address(token)), 1000, "accounting must match custody");
    }

    /// @notice The withdrawal leg must use the same tolerant transfer, otherwise
    ///         a no-return token can be locked but never released.
    function test_FinalizeWithdrawal_NoReturnToken_Releases() public {
        NoReturnERC20 token = new NoReturnERC20();
        token.mint(address(this), 1000);
        token.approve(address(router), 1000);
        router.lockERC20AndSend(NEO_L2, bytes20(uint160(0xCAFE)), address(token), 1000, "", 0);

        address recipient = address(0xBEEF);
        bytes memory msgBytes = _buildTransferMessage(7, recipient, address(token), 1000, 0);
        bytes memory proof = _proofFromTwo(msgBytes);

        router.finalizeWithdrawal(msgBytes, proof);

        assertEq(token.balanceOf(recipient), 1000, "recipient must receive the tokens");
        assertEq(router.lockedBalances(address(token)), 0, "accounting must drain");
    }

    // ─── M-7: native ETH gas stipend ─────────────────────────────────────

    /// @notice A contract wallet whose `receive()` needs more than the
    ///         hard-coded 30_000 gas stipend can never be paid. The whole
    ///         `finalizeWithdrawal` reverts, `consumedInbound` stays false, and
    ///         because the router has no recovery path the funds are stuck
    ///         forever. Note the router's own doc comment already admits this:
    ///         "30_000 may be insufficient for smart-contract wallets".
    function test_FinalizeWithdrawal_ContractWallet_ReceivesETH() public {
        vm.deal(address(this), 1 ether);
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 0);

        GasHeavyReceiver wallet = new GasHeavyReceiver();
        bytes memory msgBytes =
            _buildTransferMessage(42, address(wallet), NATIVE_ASSET_SENTINEL, 1 ether, 0);
        bytes memory proof = _proofFromTwo(msgBytes);

        router.finalizeWithdrawal(msgBytes, proof);

        assertEq(address(wallet).balance, 1 ether, "contract wallet must receive the ETH");
        assertTrue(router.consumedInbound(NEO_L2, 42), "nonce must be consumed");
        assertEq(router.lockedBalances(NATIVE_ASSET_SENTINEL), 0, "accounting must drain");
    }

    /// @notice A plain EOA must keep working — the fix must not regress the
    ///         cheap path that motivated the stipend in the first place.
    function test_FinalizeWithdrawal_EOA_StillReceivesETH() public {
        vm.deal(address(this), 1 ether);
        router.lockETHAndSend{value: 1 ether}(NEO_L2, bytes20(uint160(0xDEAD)), "", 0);

        address recipient = address(0xBEEF);
        bytes memory msgBytes =
            _buildTransferMessage(43, recipient, NATIVE_ASSET_SENTINEL, 1 ether, 0);
        bytes memory proof = _proofFromTwo(msgBytes);

        router.finalizeWithdrawal(msgBytes, proof);

        assertEq(recipient.balance, 1 ether, "EOA must receive the ETH");
    }

    // ─── helpers ─────────────────────────────────────────────────────────

    function _buildTransferMessage(
        uint64 nonce,
        address recipient,
        address asset,
        uint256 amount,
        uint64 deadline
    ) internal pure returns (bytes memory) {
        bytes memory amountBytes = _amountToLE(amount);
        bytes memory payload =
            abi.encodePacked(asset, uint32_LE(uint32(amountBytes.length)), amountBytes);

        return abi.encodePacked(
            uint32_LE(ETH_SEPOLIA),
            uint32_LE(NEO_L2),
            uint64_LE(nonce),
            uint8(1), // direction = NeoToForeign
            bytes20(0), // sender (zero on the Neo side)
            bytes20(uint160(recipient)),
            uint64_LE(deadline),
            bytes32(0), // sourceTxRef
            uint8(0), // messageType = AssetTransfer
            uint32_LE(uint32(payload.length)),
            payload
        );
    }

    function _amountToLE(uint256 amount) internal pure returns (bytes memory) {
        if (amount == 0) return hex"00";
        uint256 len = 0;
        uint256 tmp = amount;
        while (tmp > 0) {
            len++;
            tmp >>= 8;
        }
        bytes memory b = new bytes(len);
        for (uint256 i = 0; i < len; i++) {
            b[i] = bytes1(uint8(amount >> (i * 8)));
        }
        return b;
    }

    function uint32_LE(uint32 v) internal pure returns (bytes memory) {
        return abi.encodePacked(uint8(v), uint8(v >> 8), uint8(v >> 16), uint8(v >> 24));
    }

    function uint64_LE(uint64 v) internal pure returns (bytes memory) {
        bytes memory b = new bytes(8);
        for (uint256 i = 0; i < 8; i++) {
            b[i] = bytes1(uint8(v >> (8 * i)));
        }
        return b;
    }

    function _proofFromTwo(bytes memory msgBytes) internal view returns (bytes memory) {
        (uint8 v0, bytes32 r0, bytes32 s0) = vm.sign(priv0, sha256(msgBytes));
        (uint8 v1, bytes32 r1, bytes32 s1) = vm.sign(priv1, sha256(msgBytes));

        bytes memory out = new bytes(2 + 2 * 66);
        out[0] = bytes1(uint8(2));
        out[1] = bytes1(0);

        _writeSig(out, 2, 0, v0, r0, s0);
        _writeSig(out, 68, 1, v1, r1, s1);
        return out;
    }

    function _writeSig(bytes memory out, uint256 base, uint8 idx, uint8 v, bytes32 r, bytes32 s)
        private
        pure
    {
        out[base] = bytes1(idx);
        for (uint256 j = 0; j < 32; j++) {
            out[base + 1 + j] = r[j];
        }
        for (uint256 j = 0; j < 32; j++) {
            out[base + 33 + j] = s[j];
        }
        out[base + 65] = bytes1(v);
    }
}
