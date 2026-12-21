(*  Access in Strom 5, as the core reference states it: roles and accounts (A1 to A3), views (V2 to V5),
    and what an account may write about roles and accounts. Each definition names the law it models. *)

theory Strom_Access
  imports Main
begin

section \<open>Permissions, nodes and worlds\<close>

text \<open>Permissions that Strom defines (V4, and the four of Roles and accounts), and those of modules.\<close>

datatype 'p perm =
    Perm 'p              \<comment> \<open>a permission of a module, loaded or not\<close>
  | ManageAmbits | SeeAccess | ManageRoles | ManageAccounts | ManageAccess | Audit
  | Self | Anyone | Nobody
  | Star                 \<comment> \<open>\<open>*\<close>: every permission except \<open>Self\<close>, including those of modules loaded later\<close>

datatype 't kind = Root | Ambit | Role | Account | Typ 't

text \<open>
  A world, as far as access goes: the nodes that are there, their parents and types (N1), the nodes and
  permissions that each role lists (\<open>Strom.Nodes\<close>, \<open>Strom.Permissions\<close>), and the roles of each account
  (\<open>Strom.Roles\<close>) and whether it is enabled. The fields mean something only for the nodes that are there.\<close>

record ('n, 't, 'p) world =
  there      :: "'n set"
  par     :: "'n \<Rightarrow> 'n option"
  kind    :: "'n \<Rightarrow> 't kind"
  rnodes  :: "'n \<Rightarrow> 'n set"
  rperms  :: "'n \<Rightarrow> 'p perm set"
  aroles  :: "'n \<Rightarrow> 'n set"
  enabled :: "'n \<Rightarrow> bool"

text \<open>A grant is a permission on a node, and on everything under it (A1).\<close>

type_synonym ('n, 'p) grants = "('n \<times> 'p perm) set"

text \<open>An attack: a world, the accounts that the attacker controls, and what they are allowed to hold.\<close>

type_synonym ('n, 't, 'p) attack = "('n, 't, 'p) world \<times> 'n set \<times> ('n, 'p) grants"

definition edges :: "('n, 't, 'p) world \<Rightarrow> ('n \<times> 'n) set" where
  "edges W = {(x, y). x \<in> there W \<and> par W x = Some y}"

text \<open>\<open>under W x y\<close>: \<open>x\<close> is \<open>y\<close> or below it.\<close>

definition under :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> 'n \<Rightarrow> bool" where
  "under W x y \<longleftrightarrow> (x, y) \<in> (edges W)\<^sup>*"

text \<open>
  What every world satisfies: the parent of a node is there (N2), a role or an account is under a node,
  and references refer to nodes that are there, because a delete removes the references to what it
  removes (N4).\<close>

definition valid :: "('n, 't, 'p) world \<Rightarrow> bool" where
  "valid W \<longleftrightarrow>
     (\<forall>x \<in> there W. \<forall>y. par W x = Some y \<longrightarrow> y \<in> there W)
   \<and> (\<forall>x \<in> there W. kind W x \<in> {Role, Account} \<longrightarrow> par W x \<noteq> None)
   \<and> (\<forall>r \<in> there W. rnodes W r \<subseteq> there W)
   \<and> (\<forall>a \<in> there W. aroles W a \<subseteq> there W)"

text \<open>
  How the tree changes in a commit: a node that stays keeps its parent and type (N1), and a node whose
  parent is deleted is deleted too (N4). New nodes may be created anywhere, also with the id of a node
  that was deleted before.\<close>

definition evolves :: "('n, 't, 'p) world \<Rightarrow> ('n, 't, 'p) world \<Rightarrow> bool" where
  "evolves W W' \<longleftrightarrow>
     (\<forall>x \<in> there W \<inter> there W'. par W' x = par W x \<and> kind W' x = kind W x)
   \<and> (\<forall>x \<in> there W. \<forall>y. par W x = Some y \<and> y \<notin> there W' \<longrightarrow> x \<notin> there W')"

lemma under_refl [simp]: "under W x x"
  by (simp add: under_def)

lemma under_trans: "under W x y \<Longrightarrow> under W y z \<Longrightarrow> under W x z"
  unfolding under_def by (rule rtrancl_trans)

text \<open>Whoever sees a node can see the path to it: what is above a node that is there is there.\<close>

lemma under_ex:
  assumes "valid W" "under W x y" "x \<in> there W"
  shows "y \<in> there W"
proof -
  have "(x, y) \<in> (edges W)\<^sup>*" using assms(2) by (simp add: under_def)
  then show ?thesis using assms(3)
  proof (induction rule: converse_rtrancl_induct)
    case base
    then show ?case by simp
  next
    case (step x z)
    from step.hyps(1) step.prems assms(1) have "z \<in> there W" by (auto simp: edges_def valid_def)
    then show ?case by (rule step.IH)
  qed
qed

text \<open>A node that stays has the same nodes above it after a commit as before.\<close>

lemma under_keep:
  assumes "evolves W W'" "under W x y" "x \<in> there W'"
  shows "under W' x y \<and> y \<in> there W'"
proof -
  have "(x, y) \<in> (edges W)\<^sup>*" using assms(2) by (simp add: under_def)
  then have "(x, y) \<in> (edges W')\<^sup>* \<and> y \<in> there W'" using assms(3)
  proof (induction rule: converse_rtrancl_induct)
    case base
    then show ?case by simp
  next
    case (step x z)
    from step.hyps(1) have x: "x \<in> there W" "par W x = Some z" by (auto simp: edges_def)
    with assms(1) step.prems have z: "z \<in> there W'" by (auto simp: evolves_def)
    from assms(1) x step.prems have "par W' x = Some z" by (auto simp: evolves_def)
    with step.prems have "(x, z) \<in> edges W'" by (simp add: edges_def)
    with step.IH[OF z] show ?case by (meson converse_rtrancl_into_rtrancl)
  qed
  then show ?thesis by (simp add: under_def)
qed

lemma under_back:
  assumes "evolves W W'" "valid W" "under W' x y" "x \<in> there W" "x \<in> there W'"
  shows "under W x y"
proof -
  have "(x, y) \<in> (edges W')\<^sup>*" using assms(3) by (simp add: under_def)
  then have "(x, y) \<in> (edges W)\<^sup>*" using assms(4,5)
  proof (induction rule: converse_rtrancl_induct)
    case base
    then show ?case by simp
  next
    case (step x z)
    from step.hyps(1) have x': "par W' x = Some z" by (auto simp: edges_def)
    with assms(1) step.prems have x: "par W x = Some z" by (auto simp: evolves_def)
    with assms(2) step.prems have "z \<in> there W" by (auto simp: valid_def)
    moreover from x assms(1) step.prems have "z \<in> there W'" by (auto simp: evolves_def)
    moreover from x step.prems have "(x, z) \<in> edges W" by (simp add: edges_def)
    ultimately show ?case using step.IH by (meson converse_rtrancl_into_rtrancl)
  qed
  then show ?thesis by (simp add: under_def)
qed

section \<open>What roles and accounts grant (A1, A2)\<close>

text \<open>
  A2: a grant reaches no further than the node that the role or account is under. A grant on a node
  above that node counts as a grant on that node, and a grant anywhere else has no effect.\<close>

definition clip :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> 'n \<Rightarrow> 'n option" where
  "clip W pl g = (if under W g pl then Some g else if under W pl g then Some pl else None)"

lemma clip_under_place: "clip W pl g = Some g' \<Longrightarrow> under W g' pl"
  by (auto simp: clip_def split: if_splits)

lemma clip_narrows: "clip W pl g = Some g' \<Longrightarrow> under W g' g"
  by (auto simp: clip_def split: if_splits)

lemma clip_node: "clip W pl g = Some g' \<Longrightarrow> g' = g \<or> g' = pl"
  by (auto simp: clip_def split: if_splits)

lemma clip_keep:
  assumes "evolves W W'" "valid W" "g \<in> there W" "g \<in> there W'" "pl \<in> there W" "pl \<in> there W'"
  shows "clip W' pl g = clip W pl g"
proof -
  have "under W' g pl \<longleftrightarrow> under W g pl"
    using under_back[OF assms(1,2) _ assms(3,4)] under_keep[OF assms(1) _ assms(4)] by blast
  moreover have "under W' pl g \<longleftrightarrow> under W pl g"
    using under_back[OF assms(1,2) _ assms(5,6)] under_keep[OF assms(1) _ assms(6)] by blast
  ultimately show ?thesis by (simp add: clip_def)
qed

text \<open>
  \<open>covers W B x\<close>: the grants \<open>B\<close> hold the permission of \<open>x\<close> on its node, by name or, unless it is
  \<open>Self\<close>, with \<open>*\<close> (V4).\<close>

definition covers :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<times> 'p perm \<Rightarrow> bool" where
  "covers W B x \<longleftrightarrow> (\<exists>h q. (h, q) \<in> B \<and> under W (fst x) h \<and> (q = snd x \<or> (q = Star \<and> snd x \<noteq> Self)))"

lemma covers_mono: "covers W B x \<Longrightarrow> B \<subseteq> B' \<Longrightarrow> covers W B' x"
  by (auto simp: covers_def)

lemma covers_member: "x \<in> B \<Longrightarrow> covers W B x"
  unfolding covers_def by (rule exI[of _ "fst x"], rule exI[of _ "snd x"]) simp

lemma covers_below: "covers W B (g, p) \<Longrightarrow> under W g' g \<Longrightarrow> covers W B (g', p)"
  by (auto simp: covers_def intro: under_trans)

lemma covers_trans:
  assumes "covers W G x" "\<forall>y \<in> G. covers W B y"
  shows "covers W B x"
proof -
  obtain h q where hq: "(h, q) \<in> G" "under W (fst x) h" "q = snd x \<or> (q = Star \<and> snd x \<noteq> Self)"
    using assms(1) by (auto simp: covers_def)
  then obtain b q' where "(b, q') \<in> B" "under W h b" "q' = q \<or> (q' = Star \<and> q \<noteq> Self)"
    using assms(2) by (fastforce simp: covers_def)
  with hq show ?thesis by (auto simp: covers_def intro: under_trans)
qed

text \<open>What the grants of a world cover, they cover after a commit, as far as their nodes are still there.\<close>

lemma covers_keep:
  assumes "evolves W W'" "covers W B x" "fst x \<in> there W'"
  shows "covers W' {y \<in> B. fst y \<in> there W'} x"
proof -
  obtain h q where "(h, q) \<in> B" "under W (fst x) h" "q = snd x \<or> (q = Star \<and> snd x \<noteq> Self)"
    using assms(2) by (auto simp: covers_def)
  moreover from assms(1) \<open>under W (fst x) h\<close> assms(3) have "under W' (fst x) h \<and> h \<in> there W'"
    by (rule under_keep)
  ultimately show ?thesis by (auto simp: covers_def)
qed

lemma covers_across:
  assumes "evolves W W'" "valid W'" "covers W' G x" "fst x \<in> there W'" "\<forall>y \<in> G. covers W B y"
  shows "covers W' {y \<in> B. fst y \<in> there W'} x"
proof -
  obtain h q where hq: "(h, q) \<in> G" "under W' (fst x) h" "q = snd x \<or> (q = Star \<and> snd x \<noteq> Self)"
    using assms(3) by (auto simp: covers_def)
  with assms(2,4) have h: "h \<in> there W'" by (simp add: under_ex)
  from hq assms(5) have "covers W B (h, q)" by blast
  with assms(1) h have "covers W' {y \<in> B. fst y \<in> there W'} (h, q)" by (auto dest: covers_keep)
  with hq show ?thesis by (auto simp: covers_def intro: under_trans)
qed

locale strom =
  fixes imp :: "'p \<Rightarrow> 'p set"
    and meaning :: "'t kind \<Rightarrow> 'p perm set"
    and props :: "'t kind \<Rightarrow> 'q set"
    and readp :: "'t kind \<Rightarrow> 'q \<Rightarrow> 'p perm"
  assumes imp_refl: "p \<in> imp p"
    and audit_does: "Audit \<in> meaning k"
    and read_does: "q \<in> props k \<Longrightarrow> readp k q \<notin> {Anyone, Nobody} \<Longrightarrow> readp k q \<in> meaning k"
begin

text \<open>
  A1: a permission implies others of its module, which are granted with it. \<open>imp p\<close> is everything that
  \<open>p\<close> implies, \<open>p\<close> included; a permission of a module that is not loaded implies only itself. The core's
  implications are fixed. M3 keeps a module's permissions from implying those of Strom.\<close>

fun impl :: "'p perm \<Rightarrow> 'p perm set" where
  "impl (Perm p) = Perm ` imp p"
| "impl ManageAccess = {ManageAccess, ManageRoles, ManageAccounts, SeeAccess}"
| "impl ManageRoles = {ManageRoles, SeeAccess}"
| "impl ManageAccounts = {ManageAccounts, SeeAccess}"
| "impl p = {p}"

definition cl :: "'p perm set \<Rightarrow> 'p perm set" where
  "cl S = (\<Union>p \<in> S. impl p)"

lemma cl_mono: "S \<subseteq> T \<Longrightarrow> cl S \<subseteq> cl T"
  by (auto simp: cl_def)

text \<open>The permissions that Strom gives by itself, and that no role grants (V4).\<close>

definition reserved :: "'p perm set" where
  "reserved = {Self, Anyone, Nobody}"

lemma impl_reserved: "p \<notin> reserved \<Longrightarrow> impl p \<inter> reserved = {}"
  by (cases p) (auto simp: reserved_def)

lemma reserved_not_in_cl: "cl (S - reserved) \<inter> reserved = {}"
  using impl_reserved by (fastforce simp: cl_def)

text \<open>A1 and A2: what a role grants, on its own nodes only, within the node it is under. No role grants
  \<open>Self\<close>, \<open>Anyone\<close> or \<open>Nobody\<close> (V4): a rule refuses a role that lists them, and one stored before the
  rule grants none of them.\<close>

definition rg :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "rg W r = {(g', p). r \<in> there W \<and> kind W r = Role \<and>
     (\<exists>g pl. g \<in> rnodes W r \<and> par W r = Some pl \<and> clip W pl g = Some g' \<and> p \<in> cl (rperms W r - reserved))}"

text \<open>What a role grants to an account: the role's grants, within the node that the account is under (A2).\<close>

definition via :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "via W a r = {(g'', p). \<exists>g' pl. (g', p) \<in> rg W r \<and> par W a = Some pl \<and> clip W pl g' = Some g''}"

text \<open>
  What an account could ever do (A3): what all its roles grant, whether or not it is enabled. Roles that
  are not there would count too, but in these worlds every reference refers to a node that is there.\<close>

definition ag :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "ag W a = (if a \<in> there W \<and> kind W a = Account then (\<Union>r \<in> aroles W a. via W a r) else {})"

text \<open>
  What an account can do now (A1, V4): what its roles grant, and \<open>Self\<close> on itself, if it is enabled.
  A disabled account sees nothing.\<close>

definition access :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "access W a = (if a \<in> there W \<and> kind W a = Account \<and> enabled W a
                 then (\<Union>r \<in> aroles W a. via W a r) \<union> {(a, Self)} else {})"

lemma access_ever: "access W a \<subseteq> ag W a \<union> {(a, Self)}"
  by (auto simp: access_def ag_def)

lemma rg_ex:
  assumes "valid W" "x \<in> rg W r"
  shows "fst x \<in> there W"
proof -
  obtain g' p where xp: "x = (g', p)" by (cases x)
  from assms(2) xp obtain g pl where
    r: "r \<in> there W" "g \<in> rnodes W r" "par W r = Some pl" "clip W pl g = Some g'"
    by (auto simp: rg_def)
  from assms(1) r(1,2) have "g \<in> there W" by (auto simp: valid_def)
  moreover from assms(1) r(1,3) have "pl \<in> there W" by (auto simp: valid_def)
  ultimately show ?thesis using clip_node[OF r(4)] xp by auto
qed

lemma ag_ex:
  assumes "valid W" "x \<in> ag W a"
  shows "fst x \<in> there W"
proof -
  obtain g'' p where xp: "x = (g'', p)" by (cases x)
  from assms(2) xp obtain r g' pl where
    a: "a \<in> there W" and r: "(g', p) \<in> rg W r" "par W a = Some pl" "clip W pl g' = Some g''"
    by (auto simp: ag_def via_def split: if_splits)
  from rg_ex[OF assms(1) r(1)] have "g' \<in> there W" by simp
  moreover from assms(1) a r(2) have "pl \<in> there W" by (auto simp: valid_def)
  ultimately show ?thesis using clip_node[OF r(3)] xp by auto
qed

theorem role_stays_in_its_place: "x \<in> rg W r \<Longrightarrow> par W r = Some pl \<Longrightarrow> under W (fst x) pl"
  by (cases x) (auto simp: rg_def dest: clip_under_place)

theorem account_stays_in_its_place: "x \<in> ag W a \<Longrightarrow> par W a = Some pl \<Longrightarrow> under W (fst x) pl"
  by (cases x) (auto simp: ag_def via_def split: if_splits dest: clip_under_place)

text \<open>
  The grants that the roles of two accounts give them are the same if the accounts are under the same
  node and have the same roles: then they differ only in \<open>Self\<close>, each on itself.\<close>

theorem same_roles_same_grants:
  assumes "par W a = par W b" "aroles W a = aroles W b"
  shows "(\<Union>r \<in> aroles W a. via W a r) = (\<Union>r \<in> aroles W b. via W b r)"
  using assms by (simp add: via_def)

section \<open>Views (V2, V3, V5)\<close>

text \<open>
  \<open>meaning k\<close>: the permissions that do something on a node of type \<open>k\<close> (V2): that read or write one of
  its properties, invoke one of its actions, receive one of its signals, manage it, are needed to refer
  to it, or do something on a type that may be under it. \<open>Strom.Audit\<close> does something on every node.\<close>

definition held :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<Rightarrow> 'p perm set" where
  "held W G n = {p. \<exists>g. (g, p) \<in> G \<and> under W n g}"

definition does :: "'p perm set \<Rightarrow> 't kind \<Rightarrow> bool" where
  "does ps k \<longleftrightarrow> Star \<in> ps \<or> ps \<inter> meaning k \<noteq> {}"

text \<open>V2: the nodes above each node on which a grant does something, so that the path to it is shown.\<close>

definition way :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n set" where
  "way W G = {m. \<exists>g p. (g, p) \<in> G \<and> g \<in> there W \<and> does {p} (kind W g) \<and> under W g m \<and> m \<noteq> g}"

definition sees :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<Rightarrow> bool" where
  "sees W G n \<longleftrightarrow> n \<in> there W \<and> (n \<in> way W G \<or> does (held W G n) (kind W n))"

text \<open>V4: \<open>Anyone\<close> is held by whoever sees the node, \<open>Nobody\<close> by no account, and \<open>*\<close> stands for
  every permission except \<open>Self\<close>.\<close>

definition holds :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<Rightarrow> 'p perm \<Rightarrow> bool" where
  "holds W G n p \<longleftrightarrow>
     (if p = Anyone then sees W G n else p \<noteq> Nobody \<and> (p \<in> held W G n \<or> (Star \<in> held W G n \<and> p \<noteq> Self)))"

text \<open>V3: reading a property, also with \<open>Strom.Audit\<close>, except where \<open>Read\<close> is \<open>Nobody\<close>.\<close>

definition reads :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<Rightarrow> 'q \<Rightarrow> bool" where
  "reads W G n q \<longleftrightarrow> sees W G n \<and> q \<in> props (kind W n) \<and>
     (holds W G n (readp (kind W n) q) \<or> (readp (kind W n) q \<noteq> Nobody \<and> holds W G n Audit))"

text \<open>V5: what the account may do on the node, among the permissions that do something on it.\<close>

definition may :: "('n, 't, 'p) world \<Rightarrow> ('n, 'p) grants \<Rightarrow> 'n \<Rightarrow> 'p perm set" where
  "may W G n = {p. holds W G n p \<and> p \<in> meaning (kind W n)}"

lemma held_Union: "held W (\<Union>F) n = (\<Union>G \<in> F. held W G n)"
  by (auto simp: held_def)

lemma way_Union: "way W (\<Union>F) = (\<Union>G \<in> F. way W G)"
  by (auto simp: way_def)

lemma does_Union: "does (\<Union>G \<in> F. S G) k \<longleftrightarrow> (\<exists>G \<in> F. does (S G) k)"
  by (auto simp: does_def)

lemma sees_Union: "sees W (\<Union>F) n \<longleftrightarrow> (\<exists>G \<in> F. sees W G n)"
  by (auto simp: sees_def way_Union held_Union does_Union)

lemma holds_Union: "holds W (\<Union>F) n p \<longleftrightarrow> (\<exists>G \<in> F. holds W G n p)"
  by (auto simp: holds_def sees_Union held_Union)

lemma holds_sees:
  assumes "n \<in> there W" "holds W G n p" "p \<noteq> Anyone" "p \<in> meaning (kind W n)"
  shows "sees W G n"
  using assms by (auto simp: holds_def sees_def does_def split: if_splits)

lemma reads_Union: "reads W (\<Union>F) n q \<longleftrightarrow> (\<exists>G \<in> F. reads W G n q)"
proof
  assume r: "reads W (\<Union>F) n q"
  let ?k = "kind W n" and ?r = "readp (kind W n) q"
  from r have n: "n \<in> there W" and q: "q \<in> props ?k" by (auto simp: reads_def sees_def)
  show "\<exists>G \<in> F. reads W G n q"
  proof (cases "holds W (\<Union>F) n ?r")
    case True
    show ?thesis
    proof (cases "?r = Anyone")
      case True
      with r obtain G where "G \<in> F" "sees W G n"
        by (auto simp: reads_def sees_Union)
      with True q show ?thesis by (auto simp: reads_def holds_def)
    next
      case False
      with \<open>holds W (\<Union>F) n ?r\<close> obtain G where G: "G \<in> F" "holds W G n ?r"
        by (auto simp: holds_Union)
      then have "?r \<noteq> Nobody" by (auto simp: holds_def split: if_splits)
      with False q have "?r \<in> meaning ?k" by (auto intro: read_does)
      with n G False have "sees W G n" by (auto intro: holds_sees)
      with G q show ?thesis by (auto simp: reads_def)
    qed
  next
    case False
    with r have nb: "?r \<noteq> Nobody" and "holds W (\<Union>F) n Audit" by (auto simp: reads_def)
    then obtain G where G: "G \<in> F" "holds W G n Audit" by (auto simp: holds_Union)
    have "sees W G n" using holds_sees[OF n G(2) _ audit_does] by simp
    with G nb q show ?thesis by (auto simp: reads_def)
  qed
next
  assume "\<exists>G \<in> F. reads W G n q"
  then obtain G where "G \<in> F" "reads W G n q" by blast
  then show "reads W (\<Union>F) n q"
    by (auto simp: reads_def sees_Union holds_Union)
qed

lemma may_Union: "may W (\<Union>F) n = (\<Union>G \<in> F. may W G n)"
  by (auto simp: may_def holds_Union)

text \<open>
  An account's view is made of parts: what each of its roles grants it, and \<open>Self\<close> on itself. It sees,
  reads and may do exactly what one of the parts lets it, so a view can be computed from parts that
  are computed once and shared, for example by followers.\<close>

definition parts :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants set" where
  "parts W a = (if a \<in> there W \<and> kind W a = Account \<and> enabled W a
                then insert {(a, Self)} (via W a ` aroles W a) else {})"

lemma access_parts: "access W a = \<Union>(parts W a)"
  by (auto simp: access_def parts_def)

theorem view_is_made_of_parts:
  "sees W (access W a) n \<longleftrightarrow> (\<exists>P \<in> parts W a. sees W P n)"
  "reads W (access W a) n q \<longleftrightarrow> (\<exists>P \<in> parts W a. reads W P n q)"
  "may W (access W a) n = (\<Union>P \<in> parts W a. may W P n)"
  by (simp_all only: access_parts sees_Union reads_Union may_Union)

section \<open>Only the account itself holds \<open>Self\<close> (V4)\<close>

theorem no_role_grants_reserved: "x \<in> rg W r \<Longrightarrow> snd x \<notin> {Self, Anyone, Nobody}"
  using reserved_not_in_cl by (cases x) (fastforce simp: rg_def reserved_def)

text \<open>
  An account holds \<open>Self\<close> only on itself and on what is under it: not through a role, and not with
  \<open>*\<close>. Before 2026-12-21, the core allowed both.\<close>

theorem self_only_on_itself:
  assumes "holds W (access W a) n Self"
  shows "under W n a"
proof -
  from assms obtain g where g: "(g, Self) \<in> access W a" "under W n g"
    by (auto simp: holds_def held_def)
  have "g = a"
  proof (rule ccontr)
    assume "g \<noteq> a"
    with g(1) obtain r where "(g, Self) \<in> via W a r"
      by (auto simp: access_def split: if_splits)
    then obtain g' where "(g', Self) \<in> rg W r" by (auto simp: via_def)
    then show False using no_role_grants_reserved by fastforce
  qed
  with g(2) show ?thesis by simp
qed

section \<open>No one gains more than they started with (A3)\<close>

text \<open>
  A3: no account writes a role or an account that could ever do more than the writing account could
  ever do before the commit. The writing account counts with \<open>Self\<close> on itself, as the kernel counts it.\<close>

definition gr :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "gr W t = (if kind W t = Role then rg W t else ag W t)"

definition wp :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 'p) grants" where
  "wp W w = ag W w \<union> {(w, Self)}"

text \<open>A role or account that a commit leaves as it was, or only takes something away from.\<close>

definition shrunk :: "('n, 't, 'p) world \<Rightarrow> ('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> bool" where
  "shrunk W W' t \<longleftrightarrow> t \<in> there W \<and> rnodes W' t \<subseteq> rnodes W t \<and> rperms W' t \<subseteq> rperms W t
                      \<and> aroles W' t \<subseteq> aroles W t"

text \<open>
  A commit by the account \<open>w\<close>. Only A3 is checked, and only for what a commit creates or adds to: the
  permissions of S4, the references of N5 and the rules of R2 are left out, and so is A3 for what a
  commit only takes away. An attacker in this model can therefore do more than in Strom.\<close>

definition commit :: "('n, 't, 'p) world \<Rightarrow> 'n \<Rightarrow> ('n, 't, 'p) world \<Rightarrow> bool" where
  "commit W w W' \<longleftrightarrow> w \<in> there W \<and> kind W w = Account \<and> evolves W W' \<and> valid W' \<and>
     (\<forall>t \<in> there W'. \<not> shrunk W W' t \<longrightarrow> (\<forall>x \<in> gr W' t. covers W' (wp W w) x))"

text \<open>
  A commit by the server, by a service or by a handler that acts as the server: it creates and deletes
  other nodes, and takes away from roles and accounts, as a delete does when it removes the references
  to what it deletes. A handler that acts as the server for an account and writes a role or an account
  is bound by A3 (C3), so it is a commit by that account.\<close>

definition server :: "('n, 't, 'p) world \<Rightarrow> ('n, 't, 'p) world \<Rightarrow> bool" where
  "server W W' \<longleftrightarrow> evolves W W' \<and> valid W' \<and> (\<forall>t \<in> there W'. kind W' t \<in> {Role, Account} \<longrightarrow> shrunk W W' t)"

text \<open>
  An attack: a world, the accounts that the attacker controls, and what they are allowed to hold.
  The attacker commits as any account it controls, and takes over any account whose password one of
  them may set: \<open>Strom.SetPassword\<close> acts as the server and is bound by A3. The permission that it
  needs, \<open>ManageAccounts\<close>, is left out, so again the attacker can do more than in Strom.\<close>

inductive step :: "('n, 't, 'p) attack \<Rightarrow> ('n, 't, 'p) attack \<Rightarrow> bool" where
  by_attacker: "w \<in> C \<Longrightarrow> commit W w W' \<Longrightarrow>
      step (W, C, B) (W', C \<inter> there W', {x \<in> B. fst x \<in> there W'})"
| by_server: "server W W' \<Longrightarrow>
      step (W, C, B) (W', C \<inter> there W', {x \<in> B. fst x \<in> there W'})"
| takeover: "w \<in> C \<Longrightarrow> t \<in> there W \<Longrightarrow> kind W t = Account \<Longrightarrow> \<forall>x \<in> ag W t. covers W (wp W w) x \<Longrightarrow>
      step (W, C, B) (W, insert t C, insert (t, Self) B)"

text \<open>What a set of accounts holds: what they could ever do, and \<open>Self\<close> on each of them.\<close>

definition holdings :: "('n, 't, 'p) world \<Rightarrow> 'n set \<Rightarrow> ('n, 'p) grants" where
  "holdings W C = (\<Union>c \<in> C. ag W c) \<union> {(c, Self) | c. c \<in> C}"

definition safe :: "('n, 'p) grants \<Rightarrow> ('n, 't, 'p) attack \<Rightarrow> bool" where
  "safe B0 S \<longleftrightarrow> (case S of (W, C, B) \<Rightarrow>
     valid W \<and> C \<subseteq> there W \<and> (\<forall>c \<in> C. kind W c = Account) \<and> (\<forall>c \<in> C. (c, Self) \<in> B)
   \<and> (\<forall>x \<in> B. fst x \<in> there W) \<and> (\<forall>x \<in> B. x \<in> B0 \<or> (snd x = Self \<and> fst x \<in> C))
   \<and> (\<forall>c \<in> C. \<forall>x \<in> ag W c. covers W B x))"

lemma rg_shrunk:
  assumes "evolves W W'" "valid W" "valid W'" "shrunk W W' r" "x \<in> rg W' r"
  shows "x \<in> rg W r"
proof -
  obtain g' p where x: "x = (g', p)" by (cases x)
  from assms(5) x obtain g pl where
    r: "r \<in> there W'" "kind W' r = Role" "g \<in> rnodes W' r" "par W' r = Some pl"
       "clip W' pl g = Some g'" "p \<in> cl (rperms W' r - reserved)"
    by (auto simp: rg_def)
  from assms(4) have rW: "r \<in> there W" by (simp add: shrunk_def)
  with assms(1) r have same: "par W r = Some pl" "kind W r = Role" by (auto simp: evolves_def)
  from assms(4) r have g: "g \<in> rnodes W r" by (auto simp: shrunk_def)
  with assms(2) rW have gW: "g \<in> there W" by (auto simp: valid_def)
  from assms(3) r have gW': "g \<in> there W'" by (auto simp: valid_def)
  from assms(2) rW same have plW: "pl \<in> there W" by (auto simp: valid_def)
  from assms(3) r have plW': "pl \<in> there W'" by (auto simp: valid_def)
  have "clip W' pl g = clip W pl g" by (rule clip_keep[OF assms(1,2) gW gW' plW plW'])
  with r(5) have "clip W pl g = Some g'" by simp
  moreover have "p \<in> cl (rperms W r - reserved)"
    using cl_mono[of "rperms W' r - reserved" "rperms W r - reserved"] assms(4) r(6) by (auto simp: shrunk_def)
  ultimately show ?thesis using x rW same g by (auto simp: rg_def)
qed

text \<open>The heart of the proof: a commit keeps every grant of the attacker covered.\<close>

lemma safe_commit:
  assumes s: "safe B0 (W, C, B)" and ev: "evolves W W'" and valid': "valid W'"
    and a3: "\<forall>t \<in> there W'. \<not> shrunk W W' t \<longrightarrow> (\<forall>x \<in> gr W' t. covers W' G x)"
    and G: "\<forall>y \<in> G. covers W B y"
  shows "safe B0 (W', C \<inter> there W', {x \<in> B. fst x \<in> there W'})"
proof -
  let ?B = "{x \<in> B. fst x \<in> there W'}"
  from s have valid: "valid W" and C: "C \<subseteq> there W" "\<forall>c \<in> C. kind W c = Account"
    and selfs: "\<forall>c \<in> C. (c, Self) \<in> B" and Bex: "\<forall>x \<in> B. fst x \<in> there W"
    and B0: "\<forall>x \<in> B. x \<in> B0 \<or> (snd x = Self \<and> fst x \<in> C)"
    and cov: "\<forall>c \<in> C. \<forall>x \<in> ag W c. covers W B x"
    by (auto simp: safe_def)
  have kinds: "\<forall>c \<in> C \<inter> there W'. kind W' c = Account"
    using C ev by (auto simp: evolves_def)
  have covered: "covers W' ?B x" if c: "c \<in> C \<inter> there W'" and x: "x \<in> ag W' c" for c x
  proof -
    from valid' x have xex: "fst x \<in> there W'" by (rule ag_ex)
    from c kinds have kc: "kind W' c = Account" by blast
    show ?thesis
    proof (cases "shrunk W W' c")
      case False
      with a3 c x kc have "covers W' G x" by (auto simp: gr_def)
      from ev valid' this xex G show ?thesis by (rule covers_across)
    next
      case True
      obtain g'' p where xp: "x = (g'', p)" by (cases x)
      from c x xp kc obtain r g' pl where
        r: "r \<in> aroles W' c" "(g', p) \<in> rg W' r" "par W' c = Some pl" "clip W' pl g' = Some g''"
        by (auto simp: ag_def via_def split: if_splits)
      from r(2) have rex: "r \<in> there W'" and kr: "kind W' r = Role" by (auto simp: rg_def)
      show ?thesis
      proof (cases "shrunk W W' r")
        case False
        with a3 rex kr r(2) have "covers W' G (g', p)" by (auto simp: gr_def)
        from covers_below[OF this clip_narrows[OF r(4)]] xp have "covers W' G x" by simp
        from ev valid' this xex G show ?thesis by (rule covers_across)
      next
        case True
        from ev valid valid' True r(2) have rW: "(g', p) \<in> rg W r" by (rule rg_shrunk)
        from c C have cW: "c \<in> there W" "kind W c = Account" by auto
        with ev c have plW: "par W c = Some pl" using r(3) by (auto simp: evolves_def)
        from \<open>shrunk W W' c\<close> r(1) have "r \<in> aroles W c" by (auto simp: shrunk_def)
        have g'W: "g' \<in> there W" using rg_ex[OF valid rW] by simp
        have g'W': "g' \<in> there W'" using rg_ex[OF valid' r(2)] by simp
        have pW: "pl \<in> there W" using valid cW plW by (auto simp: valid_def)
        have pW': "pl \<in> there W'" using valid' c r(3) by (auto simp: valid_def)
        have "clip W' pl g' = clip W pl g'" by (rule clip_keep[OF ev valid g'W g'W' pW pW'])
        with r(4) have "clip W pl g' = Some g''" by simp
        with rW plW have "x \<in> via W c r" using xp by (auto simp: via_def)
        with cW \<open>r \<in> aroles W c\<close> have "x \<in> ag W c" by (auto simp: ag_def)
        with cov c have "covers W B x" by blast
        from ev this xex show ?thesis by (rule covers_keep)
      qed
    qed
  qed
  show ?thesis
    unfolding safe_def using valid' kinds selfs B0 by (auto intro: covered)
qed

lemma safe_step: "step S S' \<Longrightarrow> safe B0 S \<Longrightarrow> safe B0 S'"
proof (induction rule: step.induct)
  case (by_attacker w C W W' B)
  note s = by_attacker.prems
  from by_attacker.hyps(2) have e: "evolves W W'" and v: "valid W'"
    and a: "\<forall>t \<in> there W'. \<not> shrunk W W' t \<longrightarrow> (\<forall>x \<in> gr W' t. covers W' (wp W w) x)"
    by (auto simp: commit_def)
  from s by_attacker.hyps(1) have g: "\<forall>y \<in> wp W w. covers W B y"
    by (auto simp: safe_def wp_def intro: covers_member)
  show ?case by (rule safe_commit[OF s e v a g])
next
  case (by_server W W' C B)
  note s = by_server.prems
  from by_server.hyps have e: "evolves W W'" and v: "valid W'"
    and sh: "\<forall>t \<in> there W'. kind W' t \<in> {Role, Account} \<longrightarrow> shrunk W W' t"
    by (auto simp: server_def)
  have a: "\<forall>t \<in> there W'. \<not> shrunk W W' t \<longrightarrow> (\<forall>x \<in> gr W' t. covers W' {} x)"
  proof (intro ballI impI)
    fix t x assume "t \<in> there W'" "\<not> shrunk W W' t" "x \<in> gr W' t"
    with sh have "kind W' t \<noteq> Role" "kind W' t \<noteq> Account" by auto
    with \<open>x \<in> gr W' t\<close> show "covers W' {} x" by (simp add: gr_def ag_def)
  qed
  show ?case by (rule safe_commit[OF s e v a]) simp
next
  case (takeover w C t W B)
  note s = takeover.prems
  from s takeover.hyps(1) have g: "\<forall>y \<in> wp W w. covers W B y"
    by (auto simp: safe_def wp_def intro: covers_member)
  have t: "\<forall>x \<in> ag W t. covers W B x" using takeover.hyps(4) g covers_trans by blast
  have mono: "covers W (insert (t, Self) B) x" if "covers W B x" for x
    using that by (rule covers_mono) blast
  from s t takeover.hyps(2,3) show ?case by (auto simp: safe_def intro: mono)
qed

lemma safe_reach: "step\<^sup>*\<^sup>* S S' \<Longrightarrow> safe B0 S \<Longrightarrow> safe B0 S'"
  by (induction rule: rtranclp_induct) (auto intro: safe_step)

lemma safe_start:
  assumes "valid W" "C \<subseteq> there W" "\<forall>c \<in> C. kind W c = Account"
  shows "safe (holdings W C) (W, C, holdings W C)"
proof -
  have "\<forall>x \<in> holdings W C. fst x \<in> there W"
    using assms(2) by (auto simp: holdings_def dest: ag_ex[OF assms(1)])
  moreover have "\<forall>c \<in> C. \<forall>x \<in> ag W c. covers W (holdings W C) x"
    by (auto simp: holdings_def intro: covers_member)
  ultimately show ?thesis using assms by (auto simp: safe_def holdings_def)
qed

text \<open>
  The core's claim: an attacker who takes over every account they can never gains more than they
  started with. Whatever the attacker does, everything that an account it controls could ever do is
  covered by what the accounts it started with could do, on nodes that have been there since then, or
  is \<open>Self\<close> on an account it controls and on what is under that account.\<close>

theorem no_escalation:
  assumes "valid W0" "C0 \<subseteq> there W0" "\<forall>c \<in> C0. kind W0 c = Account"
    and "step\<^sup>*\<^sup>* (W0, C0, holdings W0 C0) (W, C, B)"
  shows "\<forall>c \<in> C. \<forall>x \<in> ag W c. \<exists>h q. (h, q) \<in> B \<and> under W (fst x) h
                 \<and> (q = snd x \<or> (q = Star \<and> snd x \<noteq> Self))
                 \<and> ((h, q) \<in> holdings W0 C0 \<or> (q = Self \<and> h \<in> C))"
proof -
  have s: "safe (holdings W0 C0) (W, C, B)"
    by (rule safe_reach[OF assms(4) safe_start[OF assms(1-3)]])
  show ?thesis
  proof (intro ballI)
    fix c x assume "c \<in> C" "x \<in> ag W c"
    with s have "covers W B x" by (auto simp: safe_def)
    then obtain h q where hq: "(h, q) \<in> B" "under W (fst x) h" "q = snd x \<or> (q = Star \<and> snd x \<noteq> Self)"
      unfolding covers_def by blast
    moreover from s hq(1) have "(h, q) \<in> holdings W0 C0 \<or> (q = Self \<and> h \<in> C)"
      by (auto simp: safe_def)
    ultimately show "\<exists>h q. (h, q) \<in> B \<and> under W (fst x) h \<and> (q = snd x \<or> (q = Star \<and> snd x \<noteq> Self))
                     \<and> ((h, q) \<in> holdings W0 C0 \<or> (q = Self \<and> h \<in> C))" by blast
  qed
qed

end

end
