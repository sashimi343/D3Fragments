namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Marker interface for a request that returns <typeparamref name="TResponse"/>. Common to both commands and queries.</para>
///     <para xml:lang="ja">Command/Queryに共通する、<typeparamref name="TResponse"/>を返すリクエストのマーカーインターフェース。</para>
/// </summary>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response.</para>
///     <para xml:lang="ja">応答の型。</para>
/// </typeparam>
public interface IRequest<TResponse>
{
}

/// <summary>
///     <para xml:lang="en">Marker interface identifying a request as a command (a request that changes state). Implemented by both <see cref="ICommand"/> and <see cref="ICommand{TResponse}"/>; use it to determine whether a request is a command regardless of its response.</para>
///     <para xml:lang="ja">リクエストがCommand（状態を変更するリクエスト）であることを識別するマーカーインターフェース。<see cref="ICommand"/>と<see cref="ICommand{TResponse}"/>の両方が実装しており、応答の有無にかかわらずCommandかどうかを判定する場合に使用する。</para>
/// </summary>
public interface IBaseCommand
{
}

/// <summary>
///     <para xml:lang="en">A command that returns <typeparamref name="TResponse"/> on success. Success/failure is not expressed via the response's type; a handler indicates failure by throwing (typically <see cref="DomainException"/>), and pipeline behaviors (<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>, <see cref="TransactionBehavior{TRequest, TResponse}"/>) decide whether to commit based solely on whether an exception propagated. The only exception is a command marked with <see cref="ISaveChangesOnFailure"/>, whose changes are saved (and committed) even when the handler throws a <see cref="DomainException"/>.</para>
///     <para xml:lang="ja">成功時に<typeparamref name="TResponse"/>を返すCommand。成功・失敗は応答の型では表現しない。Handlerは失敗を例外（通常は<see cref="DomainException"/>）のスローで表現し、Pipeline Behavior（<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>、<see cref="TransactionBehavior{TRequest, TResponse}"/>）は例外が伝播したかどうかだけでCommit/Rollbackを判断する。唯一の例外は<see cref="ISaveChangesOnFailure"/>を指定したCommandで、Handlerが<see cref="DomainException"/>をスローしても変更を保存（Commit）する。</para>
/// </summary>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response produced on success.</para>
///     <para xml:lang="ja">成功時に生成される応答の型。</para>
/// </typeparam>
public interface ICommand<TResponse> : IRequest<TResponse>, IBaseCommand
{
}

/// <summary>
///     <para xml:lang="en">A command that returns no response. Its handler implements <see cref="IRequestHandler{TRequest}"/>, and the command is executed through <see cref="IRequestExecutor{TRequest, TResponse}"/> with <see cref="Unit"/> as the response type. Like <see cref="ICommand{TResponse}"/>, a handler indicates failure by throwing (typically <see cref="DomainException"/>).</para>
///     <para xml:lang="ja">応答を返さないCommand。Handlerは<see cref="IRequestHandler{TRequest}"/>を実装し、応答の型を<see cref="Unit"/>とした<see cref="IRequestExecutor{TRequest, TResponse}"/>で実行する。<see cref="ICommand{TResponse}"/>と同様に、Handlerは失敗を例外（通常は<see cref="DomainException"/>）のスローで表現する。</para>
/// </summary>
public interface ICommand : ICommand<Unit>
{
}

/// <summary>
///     <para xml:lang="en">Marker interface identifying a request as a query (a read-only request). <see cref="UnitOfWorkBehavior{TRequest, TResponse}"/> does not save changes for a query.</para>
///     <para xml:lang="ja">リクエストがQuery（読み取り専用のリクエスト）であることを識別するマーカーインターフェース。<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>はQueryの変更を保存しない。</para>
/// </summary>
public interface IQuery
{
}

/// <summary>
///     <para xml:lang="en">Marker interface for a read-only request that returns <typeparamref name="TResponse"/>.</para>
///     <para xml:lang="ja">読み取り専用のリクエストであることを識別する、<typeparamref name="TResponse"/>を返すマーカーインターフェース。</para>
/// </summary>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response.</para>
///     <para xml:lang="ja">応答の型。</para>
/// </typeparam>
public interface IQuery<TResponse> : IRequest<TResponse>, IQuery
{
}

/// <summary>
///     <para xml:lang="en">Marker interface for a command that requires an explicit database transaction around handler execution (e.g. to hold a row lock before the handler runs). Most commands do not need this; a single call to <c>SaveChangesAsync</c> after a successful handler is usually sufficient.</para>
///     <para xml:lang="ja">Handler実行の前後を明示的なDBトランザクションで囲む必要があるCommand（行ロック等のため）を識別するマーカーインターフェース。多くのCommandには不要で、Handler成功後の1回の<c>SaveChangesAsync</c>で十分な場合が多い。</para>
/// </summary>
public interface ITransactionalCommand : IBaseCommand
{
}

/// <summary>
///     <para xml:lang="en">Marker interface for a command whose changes are saved even when the handler fails with a <see cref="DomainException"/> (e.g. to record a failed sign-in attempt). The changes are saved and then the <see cref="DomainException"/> is rethrown. When the command is also an <see cref="ITransactionalCommand"/>, the transaction is committed. Changes are discarded as usual for any other exception, or when the save itself fails.</para>
///     <para xml:lang="ja">Handlerが<see cref="DomainException"/>で失敗した場合も変更を保存するCommand（ログインの失敗の記録など）を識別するマーカーインターフェース。変更を保存してから<see cref="DomainException"/>を再スローする。<see cref="ITransactionalCommand"/>でもある場合は、トランザクションをCommitする。それ以外の例外の場合や、保存そのものが失敗した場合は、通常どおり変更を破棄する。</para>
/// </summary>
public interface ISaveChangesOnFailure : IBaseCommand
{
}

/// <summary>
///     <para xml:lang="en">Marker interface for a command marked with <see cref="ISaveChangesOnFailure"/> whose compensations registered through <see cref="CompensationScope"/> are invoked even when the changes of a <see cref="DomainException"/> have been saved (and committed) (e.g. to record the failure in the database while undoing the side effects outside the database). Without this marker, such a failure is not compensated, because the changes have been committed.</para>
///     <para xml:lang="ja"><see cref="ISaveChangesOnFailure"/>を指定したCommandのうち、<see cref="DomainException"/>の変更を保存（Commit）できた場合も、<see cref="CompensationScope"/>で登録した補償処理を呼び出すCommandを識別するマーカーインターフェース（失敗をデータベースに記録しつつ、データベースの外部の副作用は取り消す場合など）。このマーカーがない場合、変更がCommit済みのため、そのような失敗は補償しない。</para>
/// </summary>
public interface ICompensateOnSavedFailure : ISaveChangesOnFailure
{
}

/// <summary>
///     <para xml:lang="en">Marker interface for a command that is executed again when saving its changes causes an optimistic concurrency conflict (<see cref="ConcurrencyConflictOccurredException"/>). The changes are discarded and the whole pipeline, including the transaction and the handler, is executed again, up to <see cref="D3FragmentsApplicationOptions.MaxConflictRetryCount"/> times. A <see cref="ConflictOccurredException"/> thrown explicitly by the application is not retried. When the command is also an <see cref="ISaveChangesOnFailure"/>, a conflict thrown by the handler (for example, propagated from a command executed in a separate scope) is not retried, because the changes have already been saved. When the handler has side effects outside the database (such as calling an external API), they are repeated on each retry; execute them through <see cref="CompensationScope"/> so that the steps of a failed attempt are compensated before the command is executed again.</para>
///     <para xml:lang="ja">変更の保存で楽観ロックの競合（<see cref="ConcurrencyConflictOccurredException"/>）が発生した場合にやり直すCommandを識別するマーカーインターフェース。変更を破棄し、トランザクションとHandlerを含むPipeline全体を、最大<see cref="D3FragmentsApplicationOptions.MaxConflictRetryCount"/>回までやり直す。アプリケーションが明示的にスローした<see cref="ConflictOccurredException"/>ではやり直さない。<see cref="ISaveChangesOnFailure"/>でもある場合、Handlerがスローした競合（別スコープで実行したCommandから伝播したものなど）は、変更が保存済みのためやり直さない。HandlerがDBの外部に副作用を持つ（外部APIを呼ぶなど）場合、やり直すたびに副作用も繰り返される。<see cref="CompensationScope"/>を通して実行し、失敗した試行のステップがやり直す前に補償されるようにすること。</para>
/// </summary>
public interface IRetryOnConflict : IBaseCommand
{
}
