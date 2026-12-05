# V4.4B.2 controlled functional observations

On 2026-12-01 the previously verified V4.4B packaged application was used for
fresh-profile controlled-loopback tests. Immediately before execution, all 317
archive and extracted payload hashes and the archive/manifest identities were
rechecked using `tests/proxy-gateway-loopback/verify-v44b-candidate.py`.
This is local integrity checking, not signed publisher attestation. These tests
do not qualify a later V4.4B.2 binary or establish network containment.

The scoped SOCKS5 run used synthetic username/password authentication. Test and
Apply were observed at the local upstream and destination; a fresh response
marker displayed in the application correlated with the upstream source port
and destination receipt. Disconnect closed the controls and the application
and observer exited zero. The direct-route canary passed and no destination
`Proxy-Authorization` header was observed. The marker does not authenticate
process ownership and the header observation is not comprehensive credential
leak testing. Evidence: `artifacts/v44b2-socks-20261201-attempt1.log`, SHA-256
`7F85EB3D1497AA9D92A5FBD5D7D5D294C4A567FFE93C1DA0B2216FECF60329C6`.

A separate fresh-profile invalid-credential test observed two synthetic SOCKS
authentication rejections after Test and Apply, zero accepted authentications,
no destination receipt and no synthetic document during a two-second window.
The application and observer exited zero. This is a bounded observation and
does not prove that all routes were blocked. Evidence:
`artifacts/v44b2-socks-invalid-20261201-attempt1.log`, SHA-256
`8E7FFF426234571C671D96C3BD9C9409EF13068904A63D8F012BD1AF31D9377C`.

The scoped IPv6 run used an authenticated HTTP upstream listening only on
`::1` and an IPv4 loopback destination. Three upstream connections were
observed on IPv6 loopback, and the displayed fresh response marker correlated
with the upstream/destination ports. Disconnect and application/observer exit
zero were observed. This does not test an IPv6 destination, IPv6 on the
browser-to-gateway hop, SOCKS over IPv6, or network containment. Evidence:
`artifacts/v44b2-ipv6-20261201-attempt1.log`, SHA-256
`C365405230A8823D2C632D0C18B97BB0D6EAB27CC8AB6D12AAC16FE007FC42A6`.

Both profile locks were available after each process exit, but the operating
system can release handles at exit, so those checks do not independently prove
orderly release before exit. The controlled SOCKS fixture self-test reported
four checks including invalid credentials and an unapproved destination.
