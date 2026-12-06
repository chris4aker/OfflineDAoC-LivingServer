---
version: 1.2.3
section: The server
---
- **Fletchers sell arrows you can use** (#863; tests only). Braenwyn Fletcher in Cotswold, Falin, Edrea, Agrakor, Lenia,
  Allia and Meran Fletcher, Iohannes Aldar and Duncan Curan sold a merchant list the world shares with Hibernian and
  Midgard traders, so 24 of their 28 arrows were Hibernia's (ids ending in 3), which an Albion archer can't put in a
  quiver. Nelda, Gilley and Ainsley Fletcher had 5 of them. A merchant of a realm now shows and sells every arrow and bolt
  of another realm on its list as the same arrow or bolt of its own realm (`MerchantTradeItems.SellerRealmAmmo`); one with
  no such twin (Albion's bolts) and neutral merchants are left as they are. In the shipped world this turns all 206
  wrong-realm arrow and bolt rows at Albion, Midgard and Hibernian merchants into their own realm's. No world row is
  changed; the server log's `MERCHANT_REALM_AMMO` line names each list and realm once per run. `UT_MerchantRealmAmmo`.
