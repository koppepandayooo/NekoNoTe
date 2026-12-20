# NekoNoTe

ゲーマー向けの便利ツールをまとめた Windows アプリです。

![ホーム](docs/screenshots/home.png)

| 地震 | Roblox |
| --- | --- |
| ![地震タブ: 地震情報の一覧と震度分布の地図](docs/screenshots/earthquake.png) | ![Roblox タブ: アカウントの一覧と多重起動](docs/screenshots/roblox.png) |

## 機能

### ホーム

- 起動すると最初に開く画面。時計、直近の地震、緊急地震速報の受信の状態、Roblox のアカウント数を表示

### Roblox

- Roblox の画面でログインしてアカウントを追加
- `.ROBLOSECURITY` を貼り付けてアカウントを追加
- Roblox Account Manager の `AccountData.json` を読み込み
- アカウントの一覧表示、メモ、ログイン切れの確認
- ゲームの URL やプレイス ID、JobID を指定して、選んだアカウントで起動
- 多重起動(Roblox が先に起動していてオンにできない時は、閉じたら自動でオンになります)
- 一覧の並び順は固定です(起動しても動きません)。«…» のメニューの «上へ» «下へ» などで並び替えられます

### 地震

- 地震情報の一覧、震度分布の地図、詳細、統計
  - 緊急地震速報は、2 報目以降の内容(震度・マグニチュードなど)も一覧に反映します。通知は最初の 1 回だけです
- 緊急地震速報の通知(警報に加えて、Wolfx Project から予報も受け取ります。設定でオフにできます)
- 緊急地震速報(警報)の通知に、住んでいる都道府県の地域に主要動が届くまでのカウントダウン(気象庁が発表した到達予測時刻。発表がない時は出しません)
- 通知する最小震度を選べます。«通知しない» にすると、緊急地震速報の警報だけ通知します
- 通知の読み上げ: 通知音のあとに、通知の内容を声で読み上げます(設定の «通知» で選びます。最初はオフ)
  - ずんだもん: 前もって作った VOICEVOX:ずんだもん の声をつないで読み上げます(VOICEVOX を入れる必要はありません)。一覧にない震源の名前は飛ばします
  - PC の声: Windows に入っている読み上げの声(Haruka・Ayumi など)で読み上げます

同じネットワークに複数の PC がある時は、自動で 1 台だけが受信して他の PC に配ります(P2P地震情報への接続は IP アドレスごとに 2 つまでのため)。初回の起動で Windows のファイアウォールの確認が出たら、プライベート ネットワークを許可してください。

地震・津波の情報の発表元は気象庁です。P2P地震情報と Wolfx Project を通して受け取り、震度や到達予測時刻も気象庁の発表をそのまま表示しています(このアプリが独自に揺れや到達時刻を予想することはしていません)。

遅れたり、間違っていたり、届かないことがあります。公式の警報や避難の情報の代わりにはなりません。防災の判断はこのアプリだけに頼らず、スマートフォンの緊急速報もオンにしておいてください。

### 録音

ゲームの音や通話を録って、切り抜いて保存できます。

- さかのぼり録音: オンの間は直前 30 秒をいつも持っておき、キー(初めは Alt + R)を押すと直前の数秒(5〜30 秒)を保存します
- ふつうの «録音開始・停止» もできます
- 録る音は «PC の音»(スピーカー・ヘッドホンから出ている音)のほか、マイクなども選べます
- 波形を見ながら範囲を選んで、切り抜いて保存・WAV で書き出し
- アプリを起動した時はいつもオフです。録った音は «%APPDATA%\NekoNoTe\recordings» に入り、どこにも送りません

### ファイル変換

動画・音声・画像の形式を変えます。動画から音だけを取り出すこともできます。

- 変換には ffmpeg を使います。入っていない時は «ffmpeg を入れる» ボタンから winget で入れられます

### LAN 共有

同じネットワークの PC とファイルを送り合えます(ブラウザは使わず、アプリの中で操作します)。

- 共有をオンにすると、ほかの PC から «ドキュメント\NekoNoTe 共有» フォルダのファイルを見る・受け取る・送り込むことができます
- 相手の PC に表示されている 4 桁の PIN を入れてつなぎます(5 回間違えると 1 分間つなげません)
- 家の中のネットワーク(プライベート IP アドレス)の PC だけを相手にします。学校やカフェなど、知らない人もいるネットワークではオンにしないでください
- 最初はオフです

### オーバーレイ

ゲーム中でも画面の手前に出る小さな表示です。クリックは下のゲームにそのまま通ります。サイドバーの «設定» のすぐ上にあります。

- パフォーマンス(CPU・GPU・VRAM・メモリ・ディスク・ネットワークの使用率)と時計
- 地震: 緊急地震速報のライブ表示(続報のたびに更新・到達までのカウントダウン)、直近の地震、震度分布の地図、津波の帯、受信が切れた時の印
- 部品ごとにオン・オフ。«位置を編集» で、画面に出ている部品をマウスでつかんで好きな場所に置けます。濃さと大きさも変えられます
- «見本を出す(20 秒)» で、地震のオーバーレイの見え方を確かめられます

### 設定

起動、背景画像、使う機能など。通知(表示先と位置、表示時間、通知音、緊急地震速報・津波の音(どちらも好きな音のファイルを選べます。ogg や、mp4 などの動画の音も使えます)、読み上げ、テスト)と地震の設定は «通知・オーバーレイ» のタブにあります。

- **使う機能**: 初めて起動した時に、使う機能(地震・Roblox・録音・LAN 共有・ファイル変換)を選べます。アップデートで機能が増えた時も、もう一度選べます。選ばなかった機能はサイドバーに出さず、裏でも動かしません。あとから設定の «使う機能» で変えられます
- **通知を出さない(ゲーム中など)**: 地震の通知も音も出さず、地震タブにも切り替えません(地震の一覧には記録します)。タスクトレイのメニューからも切り替えられます。«緊急地震速報(警報)だけは出す» も選べます

### アップデート

起動時に新しいバージョンを確認して、アプリの中からアップデートできます。

## 使い方

[Releases](https://github.com/koppepandayooo/NekoNoTe/releases/latest) から `NekoNoTe-Setup-○○.exe` をダウンロードして実行してください(Windows 10 / 11、64bit)。管理者権限はいりません。

- 署名していないので、初回に SmartScreen の警告が出ることがあります。「詳細情報」→「実行」で起動できます。
- ログイン画面が出ない時は [Microsoft Edge WebView2 ランタイム](https://developer.microsoft.com/microsoft-edge/webview2/) を入れてください。

## ログイン情報について

ログイン情報(Cookie)は `%APPDATA%\NekoNoTe\roblox-accounts.dat` に、Windows の DPAPI で暗号化して保存します。保存した PC の同じ Windows ユーザーでしか読めません。Roblox 以外には送信しません。

Cookie はアカウントそのものと同じ価値があるので、他の人に渡さないでください。

## ビルド

.NET 8 SDK と Inno Setup 6 が必要です。

```
Remove-Item dist -Recurse -ErrorAction SilentlyContinue
dotnet publish NekoNoTe.csproj -c Release -o dist
ISCC.exe /DAppVersion=0.3.2 installer\NekoNoTe.iss
```

## 注意

Roblox Corporation とは関係のない非公式のツールです。複数のアカウントや多重起動の使い方によっては [Roblox の利用規約](https://en.help.roblox.com/hc/en-us/articles/115004647846-Roblox-Terms-of-Use) で問題になることがあるので、自己責任で使ってください。チートやエクスプロイトの機能はありません。アカウントの売買・共有には使わないでください(規約で禁止されています)。

## ライセンス

[GNU General Public License v3.0](LICENSE)

このプログラムは [Roblox Account Manager](https://github.com/ic3w0lf22/Roblox-Account-Manager)(作者 ic3w0lf22、GPL-3.0)のアカウント管理と多重起動の機能を元に C# / WPF で作り直し、変更を加えたものです(2026年11月)。

データの出典:

- 地震・津波の情報の発表元: 気象庁
- 地震情報・津波予報・緊急地震速報(警報): [P2P地震情報](https://www.p2pquake.net/)
- 緊急地震速報(予報を含む): [Wolfx Project](https://wolfx.jp/)(非公式のサービスです。[利用規約](https://wolfx.jp/legal/terms)。受け取ったデータはこの PC で表示するだけで、ほかへ配りません)
- 地図: 「[国土数値情報(行政区域データ)](https://nlftp.mlit.go.jp/ksj/gml/datalist/KsjTmplt-N03-2024.html)」(国土交通省、CC BY 4.0)を加工して作成

読み上げの音声:

- ずんだもんの声: **VOICEVOX:ずんだもん**
  - [VOICEVOX](https://voicevox.hiroshiba.jp/) で作った音声ファイル(`Resources\Voice\zundamon\*.mp3`)を同梱しています
  - **この音声ファイルは GPL-3.0 の対象外です。** [VOICEVOX 利用規約](https://voicevox.hiroshiba.jp/term/) と [ずんだもん 音声の利用規約](https://zunko.jp/con_ongen_kiyaku.html) に従って同梱しています。取り出して使う場合や再配布する場合は、これらの規約を守ってください(クレジットの表記が必要です。公序良俗に反する使い方、政治・宗教活動、わざと誤った情報を広めることなどは禁止されています)
- PC の声: Windows に入っている読み上げ機能を使います(音声ファイルは同梱していません)

使用しているライブラリ:

- [WPF-UI](https://github.com/lepoco/wpfui)(MIT)
- [NAudio](https://github.com/naudio/NAudio)(MIT)
- [NAudio.Vorbis](https://github.com/naudio/Vorbis)・[NVorbis](https://github.com/NVorbis/NVorbis)(MIT)
- [System.Diagnostics.PerformanceCounter](https://github.com/dotnet/runtime)(MIT)
- [System.Security.Cryptography.ProtectedData](https://github.com/dotnet/runtime)(MIT)
- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)
