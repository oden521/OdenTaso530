# Oden 動画編集

VOICEVOX で日本語のテキストからナレーションを生成し、画像・文字・字幕・キャラクターの口パク、BGM・効果音を組み合わせて MP4 を作る Windows デスクトップアプリです。プロジェクトは JSON と素材ファイルで保存します。

- [セットアップ・使い方](docs/user-guide.md)
- [要件定義](docs/video-editor-requirements.md)

## Windows版をダウンロード

[Windows x64版 ZIP](release-assets/OdenEditor-win-x64.zip) を開き、GitHub のダウンロードボタンから保存してください。ZIP をすべて展開し、`OdenEditor.App.exe` を起動します。準備するランタイム、VOICEVOX、FFmpeg の手順は[操作説明書](docs/user-guide.md#1-初回セットアップ)にあります。

インストール済みの VOICEVOX は、最初に `vv-engine/run.exe` を登録すると自動起動できます。 [エンジン自動起動の設定](docs/user-guide.md#voicevox-engine-の自動起動を設定する)

## ソースから起動

Windows に .NET 10 SDK、VOICEVOX、FFmpeg を用意し、リポジトリのルートから実行します。

```powershell
dotnet run --project src/OdenEditor.App
```

Windows x64 の配布用ファイルを生成する場合は、次のコマンドを実行します。実行先の PC には .NET 10 **Desktop Runtime（x64）** が必要です。

```powershell
dotnet publish src/OdenEditor.App -c Release -r win-x64 --self-contained false -o publish/win-x64
```

## 検証

```powershell
dotnet build OdenEditor.slnx
dotnet run --project tests/OdenEditor.Smoke
```

スモークチェックはテスト用の VOICEVOX 応答と実際の FFmpeg を使い、エンジンの起動・再利用・終了、音声連結、字幕の更新、原稿分割、JSON の復元、MP4 の形式とシーン境界を検証します。Windows 上でのアプリ操作と実際の VOICEVOX の接続は、[実機での確認手順](docs/user-guide.md#実機での確認手順)に沿って確認できます。
