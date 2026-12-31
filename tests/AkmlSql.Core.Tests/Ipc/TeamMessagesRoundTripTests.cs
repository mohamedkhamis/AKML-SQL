using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;
using Xunit;

namespace AkmlSql.Core.Tests.Ipc
{
    /// <summary>
    /// Spec 048 (T014, contracts/ipc-team.md): every new Team-mode DTO round-trips through MessagePack with every field set,
    /// and the keys appended to existing DTOs are additive — an older peer's payload reads with the new fields at their
    /// defaults, and an older peer reads a new payload by ignoring the keys it does not know.
    /// </summary>
    public class TeamMessagesRoundTripTests
    {
        public static TheoryData<Type> NewDtoTypes()
        {
            var data = new TheoryData<Type>();
            foreach (var t in new[]
            {
                // TeamAccountMessages.cs
                typeof(SignInRequest), typeof(SignInResponse), typeof(SignOutRequest), typeof(SignOutResponse),
                typeof(AccountGetRequest), typeof(AccountGetResponse), typeof(PasswordChangeRequest), typeof(PasswordChangeResponse),
                typeof(SessionListRequest), typeof(SessionListResponse), typeof(SessionEndRequest), typeof(SessionEndResponse),
                typeof(AccountDto), typeof(SessionDto), typeof(AccountNoticeMessage), typeof(AnswerComingMessage),
                // TeamAdminMessages.cs
                typeof(TeamStatusRequest), typeof(TeamStatusResponse), typeof(TeamEnableRequest), typeof(TeamEnableResponse),
                typeof(TeamDisableRequest), typeof(TeamDisableResponse), typeof(UserAdminRequest), typeof(UserEditDto),
                typeof(UserAdminResponse), typeof(UserDto), typeof(RoleAdminRequest), typeof(RoleDto), typeof(RoleAdminResponse),
                typeof(SharedConnectionAdminRequest), typeof(SharedConnectionDto), typeof(ConnectionGrantDto),
                typeof(ConnectionTestDto), typeof(SharedConnectionAdminResponse), typeof(TeamPolicyRequest), typeof(TeamPolicyDto),
                typeof(TeamPolicyResponse), typeof(BackupRequest), typeof(BackupStatusDto), typeof(BackupFileDto),
                typeof(BackupResponse), typeof(AuditSearchRequest), typeof(AuditSearchResponse), typeof(AuditEntryDto),
                typeof(DirectoryRequest), typeof(DirectoryResponse), typeof(DirectoryUserDto),
                // LibraryMessages.cs
                typeof(LibraryRequest), typeof(LibraryResponse), typeof(FolderDto), typeof(QueryHeaderDto), typeof(QueryDto),
                typeof(VersionDto), typeof(LibraryActionRequest), typeof(ImportFileDto), typeof(LibraryActionResponse),
                typeof(FolderGrantsRequest), typeof(FolderGrantDto), typeof(FolderGrantsResponse),
                // TeamConnectionMessages.cs
                typeof(ConnectionsListRequest), typeof(ConnectionsListResponse), typeof(SharedConnectionSummaryDto),
                typeof(PersonalConnectionDto), typeof(PersonalConnectionRequest), typeof(PersonalConnectionResponse),
                // PreferencesMessages.cs
                typeof(PreferencesRequest), typeof(PreferencesResponse), typeof(TeamContentRequest), typeof(TeamContentResponse),
            })
            {
                data.Add(t);
            }
            return data;
        }

        [Theory]
        [MemberData(nameof(NewDtoTypes))]
        public void Every_new_dto_round_trips_with_every_field_set(Type type)
        {
            var original = Populate(type, depth: 0);
            var bytes = MessagePackSerializer.Serialize(type, original);
            var back = MessagePackSerializer.Deserialize(type, bytes);

            Assert.Equal(JsonSerializer.Serialize(original, type), JsonSerializer.Serialize(back, type));
        }

        [Fact]
        public void Message_numbers_are_the_contract_ones()
        {
            Assert.Equal(231, MessageTypes.SignInRequest);
            Assert.Equal(232, MessageTypes.SignInResponse);
            Assert.Equal(261, MessageTypes.LibraryRequest);
            Assert.Equal(263, MessageTypes.LibraryActionRequest);
            Assert.Equal(275, MessageTypes.DirectoryRequest);
            Assert.Equal(276, MessageTypes.DirectoryResponse);
            Assert.Equal(277, MessageTypes.AccountNotice);
            Assert.Equal(278, MessageTypes.AnswerComing);

            // Every request is odd and its response the next number, from 231 to 276.
            var codes = typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(int))
                .Select(f => (Name: f.Name, Code: (int)f.GetRawConstantValue()!))
                .Where(c => c.Code >= 231 && c.Code <= 276)
                .ToDictionary(c => c.Code, c => c.Name);
            Assert.Equal(46, codes.Count);
            for (var code = 231; code <= 275; code += 2)
            {
                Assert.EndsWith("Request", codes[code]);
                Assert.Equal(codes[code].Replace("Request", "Response"), codes[code + 1]);
            }
        }

        // ------------------------------------------------------------- appended keys on existing DTOs

        // UI test 2026-12-29, AD-21: a page or an engine from before the "failed only" keys.
        [Fact]
        public void Old_audit_search_messages_read_as_every_outcome()
        {
            var request = MessagePackSerializer.Deserialize<AuditSearchRequest>(MessagePackSerializer.Serialize(
                new object?[] { "u1", new[] { "sign_in" }, null, null, null, null, 100, 50, false, 7L }));
            Assert.Equal((100, 7L), (request.Offset, request.SnapshotId!.Value));
            Assert.False(request.FailedOnly);
            Assert.False(MessagePackSerializer.Deserialize<AuditSearchResponse>(MessagePackSerializer.Serialize(
                new object?[] { Array.Empty<object>(), 3, 7L, null })).FailedOnly);
        }

        // UI test 2026-12-29, ST-1: a page from before the patch key saves its whole document.
        [Fact]
        public void Old_preferences_request_reads_with_no_patch()
        {
            var legacy = MessagePackSerializer.Serialize(new object?[] { "set", "settings", "{}", null });
            var back = MessagePackSerializer.Deserialize<PreferencesRequest>(legacy);
            Assert.Equal("{}", back.Json);
            Assert.Null(back.Patch);
        }

        // UI test 2026-12-29, LQ-14 and LQ-20: an engine from before does not count and names no time.
        [Fact]
        public void Old_library_rows_read_with_no_counts_and_no_deletion_time()
        {
            var folder = MessagePackSerializer.Deserialize<FolderDto>(
                MessagePackSerializer.Serialize(new object?[] { "f1", null, "Bin", "private", "owner", "owner", null }));
            Assert.Equal("Bin", folder.Name);
            Assert.Null(folder.QueryCount);
            Assert.Null(folder.SubfolderCount);
            Assert.Null(folder.DeletedEarlierCount);

            var header = MessagePackSerializer.Deserialize<QueryHeaderDto>(MessagePackSerializer.Serialize(
                new object?[] { "q1", "f1", "Orders", null, null, null, "sqlserver", DateTimeOffset.UnixEpoch, "Ana", 3, null, true }));
            Assert.Equal(3, header.Version);
            Assert.Null(header.DeletedUtc);
        }

        [Fact]
        public void Old_handshake_request_reads_with_no_session_token()
        {
            var legacy = MessagePackSerializer.Serialize(new object?[] { null, "bearer", "1.0.0", 1, 1, "Edge", "page-instance-id-0001" });
            var back = MessagePackSerializer.Deserialize<HandshakeRequest>(legacy);
            Assert.Null(back.SessionToken);
            Assert.Equal("bearer", back.BearerToken);
            Assert.Equal("page-instance-id-0001", back.ClientInstanceId);
        }

        [Fact]
        public void Old_handshake_response_reads_with_no_team_fields()
        {
            var legacy = MessagePackSerializer.Serialize(new object?[]
            {
                HandshakeStatus.Ok, "1.26.0", 1, new[] { "core.format.v1" }, null, null, null, null, "service", @"NT AUTHORITY\SYSTEM",
            });
            var back = MessagePackSerializer.Deserialize<HandshakeResponse>(legacy);
            Assert.Null(back.TeamMode);
            Assert.Null(back.Account);
            Assert.False(back.CanManageTeamHere);
            Assert.Equal("service", back.HostKind);
        }

        [Fact]
        public void New_handshake_fields_round_trip()
        {
            var response = new HandshakeResponse
            {
                Status = HandshakeStatus.SignInRequired,
                TeamMode = TeamStates.On,
                CanManageTeamHere = true,
                Account = new AccountDto { UserId = "owner", Username = "admin", SignInSessionId = "s1", Permissions = new[] { "users.manage" } },
            };
            var back = MessagePackSerializer.Deserialize<HandshakeResponse>(MessagePackSerializer.Serialize(response));
            Assert.Equal("sign_in_required", back.Status);
            Assert.Equal("on", back.TeamMode);
            Assert.True(back.CanManageTeamHere);
            Assert.Equal("s1", back.Account!.SignInSessionId);

            var request = new HandshakeRequest { SessionToken = "raw-token" };
            Assert.Equal("raw-token", MessagePackSerializer.Deserialize<HandshakeRequest>(MessagePackSerializer.Serialize(request)).SessionToken);
        }

        [Fact]
        public void Old_connection_info_reads_with_no_team_connection_ids()
        {
            var legacy = MessagePackSerializer.Serialize(new object?[] { "session-1", "Server=.;", 16, 3, "Northwind", 0, false, null });
            var back = MessagePackSerializer.Deserialize<ConnectionInfo>(legacy);
            Assert.Null(back.SharedConnectionId);
            Assert.Null(back.PersonalConnectionId);
            Assert.Equal("Northwind", back.DatabaseName);
        }

        [Fact]
        public void Old_test_connection_messages_read_with_no_team_fields()
        {
            var request = MessagePackSerializer.Deserialize<TestSqlConnectionRequest>(
                MessagePackSerializer.Serialize(new object?[] { "Server=.;", 0, null, false }));
            Assert.Null(request.SharedConnectionId);
            Assert.Null(request.PersonalConnectionId);

            var response = MessagePackSerializer.Deserialize<TestSqlConnectionResponse>(
                MessagePackSerializer.Serialize(new object?[] { true, null, "SQL Server 17", null, false }));
            Assert.Null(response.LoginCanWrite);
            Assert.True(response.Ok);
        }

        [Fact]
        public void Old_list_databases_request_reads_with_no_shared_connection()
        {
            var back = MessagePackSerializer.Deserialize<ListDatabasesRequest>(
                MessagePackSerializer.Serialize(new object?[] { "", "session-1", 0, null }));
            Assert.Null(back.SharedConnectionId);
            Assert.Equal("session-1", back.SessionId);
        }

        [Fact]
        public void Old_history_search_reads_with_no_review_user()
        {
            var legacy = MessagePackSerializer.Serialize(new object?[]
            {
                "select", null, null, null, null, null, false, false, 0, 100, null, null, null, null, false, null,
            });
            var back = MessagePackSerializer.Deserialize<HistorySearchRequest>(legacy);
            Assert.Null(back.ForUserId);
            Assert.Equal("select", back.SearchText);
        }

        [Fact]
        public void An_older_peer_reads_a_new_payload_by_ignoring_the_new_keys()
        {
            var bytes = MessagePackSerializer.Serialize(new HandshakeRequest { BearerToken = "b", SessionToken = "s", ClientInstanceId = "page-instance-id-0001" });
            var old = MessagePackSerializer.Deserialize<OldHandshakeRequest>(bytes);
            Assert.Equal("b", old.BearerToken);
            Assert.Equal("page-instance-id-0001", old.ClientInstanceId);
        }

        /// <summary>The shape of <see cref="HandshakeRequest"/> before spec 048 (keys 0–6).</summary>
        [MessagePackObject]
        public sealed class OldHandshakeRequest
        {
            [Key(0)] public string? PairingPin { get; set; }
            [Key(1)] public string? BearerToken { get; set; }
            [Key(2)] public string WebVersion { get; set; } = string.Empty;
            [Key(3)] public int ProtocolVersionMax { get; set; }
            [Key(4)] public int ProtocolVersionMin { get; set; }
            [Key(5)] public string? BrowserLabel { get; set; }
            [Key(6)] public string? ClientInstanceId { get; set; }
        }

        // ------------------------------------------------------------- population helper

        private static readonly DateTimeOffset Moment = new(2026, 11, 25, 10, 30, 0, TimeSpan.Zero);

        private static object Populate(Type type, int depth)
        {
            var instance = Activator.CreateInstance(type)!;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
            {
                property.SetValue(instance, SampleFor(property.PropertyType, property.Name, depth));
            }
            return instance;
        }

        private static object? SampleFor(Type type, string name, int depth)
        {
            if (type == typeof(string)) return "v-" + name;
            if (type == typeof(bool)) return true;
            if (type == typeof(int)) return 7;
            if (type == typeof(int?)) return 8;
            if (type == typeof(long)) return 9L;
            if (type == typeof(long?)) return 10L;
            if (type == typeof(bool?)) return true;
            if (type == typeof(DateTimeOffset)) return Moment;
            if (type == typeof(DateTimeOffset?)) return Moment.AddHours(1);
            if (type == typeof(byte[])) return new byte[] { 1, 2, 3 };
            if (type == typeof(string[])) return new[] { "a-" + name, "b-" + name };
            if (type.IsArray)
            {
                var element = type.GetElementType()!;
                var array = Array.CreateInstance(element, 1);
                array.SetValue(depth < 2 ? Populate(element, depth + 1) : Activator.CreateInstance(element), 0);
                return array;
            }
            if (type.IsClass && type.GetCustomAttribute<MessagePackObjectAttribute>() != null)
                return depth < 2 ? Populate(type, depth + 1) : Activator.CreateInstance(type);
            throw new NotSupportedException($"No sample for {type} ({name}).");
        }
    }
}
